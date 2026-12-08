using System;
using System.Windows;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace DynamicIsland
{
    /// <summary>
    /// Значок в трее (Images\icon.ico). Левый и правый клик открывают собственное меню
    /// (TrayMenuWindow) вместо стандартного контекстного.
    /// </summary>
    internal sealed class TrayIconManager : IDisposable
    {
        private readonly WinForms.NotifyIcon icon;
        private readonly TrayMenuWindow menu;

        public TrayIconManager(Action reset, Action clearCache, Action exit, Action startupChanged)
        {
            menu = new TrayMenuWindow(reset, clearCache, exit, startupChanged);

            icon = new WinForms.NotifyIcon
            {
                Icon = LoadIcon(),
                Text = "Dynamic Island",
                Visible = true
            };

            icon.MouseUp += OnMouseUp;
        }

        private void OnMouseUp(object? sender, WinForms.MouseEventArgs e)
        {
            if (e.Button != WinForms.MouseButtons.Left && e.Button != WinForms.MouseButtons.Right)
                return;

            menu.ToggleAt(WinForms.Cursor.Position);
        }

        private static Drawing.Icon LoadIcon()
        {
            try
            {
                var info = Application.GetResourceStream(new Uri("pack://application:,,,/Images/icon.ico"));

                if (info != null)
                {
                    using var stream = info.Stream;
                    return new Drawing.Icon(stream, WinForms.SystemInformation.SmallIconSize);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DynamicIsland] Tray icon: {ex}");
            }

            return Drawing.SystemIcons.Application;
        }

        public void Dispose()
        {
            icon.MouseUp -= OnMouseUp;
            icon.Visible = false; // иначе значок остаётся в трее до наведения мыши
            icon.Dispose();

            menu.CloseForReal();
        }
    }
}
