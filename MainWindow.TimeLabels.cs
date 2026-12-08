using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DynamicIsland
{
    // Подписи времени у шкалы прогресса (CurrentTimeText и DurationText) имеют автоширину,
    // а у шрифта цифры разной ширины («1» уже «2»). Из-за этого средняя колонка со шкалой
    // менялась вместе с цифрами: на 0:11 шкала была длиннее, на 0:22 короче.
    //
    // Теперь у подписей минимальная ширина «худшего» случая: все цифры берутся самыми
    // широкими. Ширина зависит только от числа знаков (0:11 и 0:22 занимают одинаково),
    // и шкала не двигается. Ширина считается по длительности трека, поэтому не меняется
    // и при переходе от 9:59 к 10:00.
    public partial class MainWindow
    {
        private int lastTimeLabelPattern = -1;

        // Вызывается из InitializeIslandDrag (то есть из OnInitialized).
        private void InitializeTimeLabels()
        {
            // Если шрифт умеет, цифры сразу делаются одной ширины.
            Typography.SetNumeralAlignment(CurrentTimeText, FontNumeralAlignment.Tabular);
            Typography.SetNumeralAlignment(DurationText, FontNumeralAlignment.Tabular);

            // Текст в подписи должен прижиматься к своей стороне, а не к левому краю.
            CurrentTimeText.TextAlignment = TextAlignment.Left;
            DurationText.TextAlignment = TextAlignment.Right;

            var descriptor = DependencyPropertyDescriptor.FromProperty(
                TextBlock.TextProperty, typeof(TextBlock));

            descriptor.AddValueChanged(DurationText, (_, _) => StabilizeTimeLabels());
            descriptor.AddValueChanged(CurrentTimeText, (_, _) => StabilizeTimeLabels());

            Loaded += (_, _) => StabilizeTimeLabels();
        }

        private void StabilizeTimeLabels()
        {
            string current = CurrentTimeText.Text ?? "";
            string duration = DurationText.Text ?? "";

            // Пока длительность неизвестна (0:00), берём более длинную из двух строк.
            string pattern = duration.Length >= current.Length ? duration : current;

            if (pattern.Length == 0)
                return;

            // Ширина зависит только от длины строки, поэтому пересчитываем при её смене.
            int key = pattern.Length * 1000 + duration.Length;

            if (key == lastTimeLabelPattern)
                return;

            lastTimeLabelPattern = key;

            CurrentTimeText.MinWidth = MeasureWidestText(CurrentTimeText, pattern);
            DurationText.MinWidth = MeasureWidestText(DurationText, duration.Length > 0 ? duration : pattern);
        }

        // Ширина строки, в которой каждая цифра заменена самой широкой цифрой шрифта.
        private double MeasureWidestText(TextBlock block, string text)
        {
            var typeface = new Typeface(
                block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);

            double pixelsPerDip = VisualTreeHelper.GetDpi(block).PixelsPerDip;

            double Measure(string value) => new FormattedText(
                value,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                typeface,
                block.FontSize,
                Brushes.White,
                pixelsPerDip).WidthIncludingTrailingWhitespace;

            char widest = '0';
            double widestWidth = 0;

            for (char digit = '0'; digit <= '9'; digit++)
            {
                double width = Measure(digit.ToString());

                if (width > widestWidth)
                {
                    widestWidth = width;
                    widest = digit;
                }
            }

            var worst = text.ToCharArray();

            for (int i = 0; i < worst.Length; i++)
            {
                if (char.IsDigit(worst[i]))
                    worst[i] = widest;
            }

            // Небольшой запас: дробную часть пикселя не округлять вниз.
            return Math.Ceiling(Measure(new string(worst))) + 1;
        }
    }
}