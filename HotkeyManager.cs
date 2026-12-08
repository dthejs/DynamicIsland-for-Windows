using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DynamicIsland
{
    /// <summary>
    /// Регистрирует глобальные горячие клавиши через RegisterHotKey.
    /// Работает только из UI-потока окна, к которому подключён.
    /// </summary>
    internal sealed class HotkeyManager : IDisposable
    {
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_NOREPEAT = 0x4000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private readonly HashSet<HotkeyAction> registered = new();
        private HwndSource? source;

        public event Action<HotkeyAction>? Pressed;

        public void Attach(IntPtr hwnd)
        {
            if (source != null)
                return;

            source = HwndSource.FromHwnd(hwnd);
            source?.AddHook(WndProc);
        }

        /// <summary>Возвращает false, если сочетание занято другим приложением.</summary>
        public bool Register(HotkeyAction action, HotkeyBinding binding)
        {
            Unregister(action);

            if (source == null)
                return false;

            uint modifiers = binding.Modifiers | MOD_NOREPEAT;

            if (!RegisterHotKey(source.Handle, IdOf(action), modifiers, (uint)binding.VirtualKey))
                return false;

            registered.Add(action);
            return true;
        }

        public void Unregister(HotkeyAction action)
        {
            if (source == null || !registered.Remove(action))
                return;

            UnregisterHotKey(source.Handle, IdOf(action));
        }

        public void UnregisterAll()
        {
            foreach (var action in registered.ToList())
                Unregister(action);
        }

        private static int IdOf(HotkeyAction action) => (int)action + 1;

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY)
            {
                var action = (HotkeyAction)(wParam.ToInt32() - 1);

                if (registered.Contains(action))
                {
                    handled = true;
                    Pressed?.Invoke(action);
                }
            }

            return IntPtr.Zero;
        }

        public void Dispose()
        {
            UnregisterAll();

            source?.RemoveHook(WndProc);
            source = null;
        }
    }
}
