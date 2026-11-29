using System;
using System.Globalization;
using System.Windows.Data;
using ZenTimings.Localization;

namespace ZenTimings.Converters
{
    /// <summary>
    /// "N/A" is the internal placeholder for a value that is not there (the core and the timing panels use it, and code
    /// compares against it). It is shown as the NotAvailable text of the current language.
    /// </summary>
    public static class NotAvailable
    {
        public const string Placeholder = "N/A";

        public static string Text => UiText.Get("NotAvailableShort");

        /// <summary>True for the placeholder and for its translation.</summary>
        public static bool Is(string value)
        {
            return value == Placeholder || (value != null && value == Text);
        }
    }

    /// <summary>Shows the "N/A" placeholder in the current language; other values unchanged.</summary>
    public class NotAvailableTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value as string == NotAvailable.Placeholder ? NotAvailable.Text : value;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    /// <summary>True when a text is the not available placeholder (in English or the current language), for styles.</summary>
    public class IsNotAvailableConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return NotAvailable.Is(value as string);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }
}
