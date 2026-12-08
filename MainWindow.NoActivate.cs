using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace DynamicIsland
{
    // Клик по островку или панели настроек не должен забирать фокус у игры:
    // иначе персонаж перестаёт слушаться, пока не кликнешь по окну игры.
    //
    // Как и в первой версии: окну ставится стиль WS_EX_NOACTIVATE и добавляется обработка
    // WM_MOUSEACTIVATE (MA_NOACTIVATE). Клики при этом доходят как обычно.
    //
    // Исключение: места, где нужна клавиатура (поле «Город» и запись горячей клавиши).
    // Клик по ним на время ввода включает «режим клавиатуры»: стиль снимается, окно
    // активируется. Когда ввод закончен, стиль возвращается, а фокус отдаётся окну,
    // которое было активно до этого (игре).
    public partial class MainWindow
    {
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private IntPtr windowHandle = IntPtr.Zero;

        // Идёт ввод с клавиатуры: окно временно активно.
        private bool keyboardMode;

        // Окно, которое было активно, пока мы не взяли фокус ради ввода.
        private IntPtr windowToRestore = IntPtr.Zero;

        // Вызывается из InitializeIslandDrag (то есть из OnInitialized, до показа окна).
        private void InitializeNoActivate()
        {
            // Не забираем фокус и при самом появлении окна.
            ShowActivated = false;

            // Выполняется внутри base.OnSourceInitialized, до кода, который ставит ToolWindow:
            // тот читает текущий стиль и дописывает свои биты, поэтому NOACTIVATE остаётся.
            SourceInitialized += (_, _) =>
            {
                windowHandle = new WindowInteropHelper(this).Handle;

                SetNoActivate(true);

                HwndSource.FromHwnd(windowHandle)?.AddHook(NoActivateHook);
            };

            // handledEventsToo: нажатие могло быть помечено обработанным (жесты, ручки).
            AddHandler(
                UIElement.PreviewMouseLeftButtonDownEvent,
                new MouseButtonEventHandler(OnPreviewMouseDownForKeyboard),
                true);

            AddHandler(
                Keyboard.LostKeyboardFocusEvent,
                new KeyboardFocusChangedEventHandler(OnAnyLostKeyboardFocus),
                true);

            // Пользователь сам ушёл в другое приложение: возвращаем окну «неактивируемость».
            Deactivated += (_, _) => LeaveKeyboardMode(restoreForeground: false);
        }

        private void SetNoActivate(bool enabled)
        {
            if (windowHandle == IntPtr.Zero)
                return;

            long style = GetWindowLongPtr(windowHandle, GWL_EXSTYLE).ToInt64();

            style = enabled
                ? style | WS_EX_NOACTIVATE
                : style & ~(long)WS_EX_NOACTIVATE;

            SetWindowLongPtr(windowHandle, GWL_EXSTYLE, new IntPtr(style));
        }

        private IntPtr NoActivateHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE && !keyboardMode)
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }

            return IntPtr.Zero;
        }

        // ---------- Режим клавиатуры ----------

        private void OnPreviewMouseDownForKeyboard(object sender, MouseButtonEventArgs e)
        {
            UIElement? target = FindKeyboardTarget(e.OriginalSource as DependencyObject);

            if (target != null)
            {
                if (!keyboardMode)
                    EnterKeyboardMode();

                return;
            }

            // Клик по островку во время ввода: ввод закончен, фокус возвращается игре.
            if (keyboardMode)
            {
                Keyboard.ClearFocus();
                LeaveKeyboardMode(restoreForeground: true);
            }
        }

        private void EnterKeyboardMode()
        {
            keyboardMode = true;

            IntPtr foreground = GetForegroundWindow();

            if (foreground != IntPtr.Zero && foreground != windowHandle && IsWindow(foreground))
                windowToRestore = foreground;

            SetNoActivate(false);

            // Синхронно, до обработчиков поля или ручки: им нужен уже активный Window.
            Activate();
        }

        private void LeaveKeyboardMode(bool restoreForeground)
        {
            if (!keyboardMode)
                return;

            keyboardMode = false;

            SetNoActivate(true);

            IntPtr target = windowToRestore;
            windowToRestore = IntPtr.Zero;

            // Если окно уже неактивно, пользователь сам ушёл в другое приложение:
            // его выбор не перебиваем.
            if (restoreForeground && IsActive && target != IntPtr.Zero && IsWindow(target))
                SetForegroundWindow(target);
        }

        // Ввод закончен (фокус ушёл в никуда, например по Enter): возвращаем фокус игре.
        private void OnAnyLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (!keyboardMode || e.NewFocus != null)
                return;

            LeaveKeyboardMode(restoreForeground: true);
        }

        // Элемент под курсором, которому нужна клавиатура: поле «Город» или поле горячей клавиши.
        private UIElement? FindKeyboardTarget(DependencyObject? element)
        {
            while (element != null)
            {
                if (element is TextBox textBox)
                    return textBox;

                if (element is Border border)
                {
                    foreach (var row in hotkeyRows.Values)
                    {
                        if (ReferenceEquals(row.ChipHost, border))
                            return border;
                    }

                    if (IsSystemKeyChip(border))
                        return border;
                }

                element = element is Visual || element is Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }

            return null;
        }

        // ---------- Клавиши-модификаторы ----------

        // Keyboard.Modifiers в окне, которое никогда не бывает активным, может показывать
        // устаревшее состояние. Поэтому состояние клавиш берётся у системы напрямую.
        private static bool IsKeyPhysicallyDown(int virtualKey) =>
            (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

        private static bool IsCtrlDown() => IsKeyPhysicallyDown(0x11);   // VK_CONTROL

        private static bool IsAltDown() => IsKeyPhysicallyDown(0x12);    // VK_MENU

        private static bool IsShiftDown() => IsKeyPhysicallyDown(0x10);  // VK_SHIFT

        private static bool IsWinDown() =>
            IsKeyPhysicallyDown(0x5B) || IsKeyPhysicallyDown(0x5C);      // VK_LWIN, VK_RWIN
    }
}
