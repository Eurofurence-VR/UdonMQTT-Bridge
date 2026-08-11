using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace UdonMQTT_Bridge.Converters
{
    /// <summary>
    /// Converts a bool to a status indicator brush: true=green, false=red.
    /// </summary>
    public class BoolToStatusBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool ok = value is bool b && b;
            return ok
                ? new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E))
                : new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Converts a bool to a short status text: true=Connected/Active, false=Disconnected/Inactive.
    /// Optional parameter overrides the "true" text.
    /// </summary>
    public class BoolToStatusTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool ok = value is bool b && b;
            if (parameter is string parts)
            {
                var split = parts.Split('|');
                return ok ? split[0] : (split.Length > 1 ? split[1] : "No");
            }
            return ok ? "Connected" : "Disconnected";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Inverts a bool value.
    /// </summary>
    public class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b ? !b : value;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b ? !b : value;
    }

    /// <summary>
    /// Converts bool to Visibility: true=Visible, false=Collapsed.
    /// </summary>
    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Converts bool to Visibility: true=Collapsed, false=Visible (inverse).
    /// </summary>
    public class InverseBoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Converts uptime seconds (double) to a human-readable HH:mm:ss string.
    /// </summary>
    public class UptimeConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is double seconds)
            {
                var ts = TimeSpan.FromSeconds(seconds);
                return ts.TotalHours >= 1
                    ? $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                    : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
            }
            return "00:00";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Returns Hot Pink when the named property is in the changed set; Cool Slate otherwise.
    /// Value: IReadOnlySet&lt;string&gt;, Parameter: property name.
    /// </summary>
    public class ChangedPropertyBrushConverter : IValueConverter
    {
        private static readonly SolidColorBrush Changed   = new(Color.FromRgb(0xF1, 0x3C, 0xA3));
        private static readonly SolidColorBrush Unchanged = new(Color.FromRgb(0x7A, 0x8F, 0xA0));

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is IReadOnlySet<string> set && parameter is string key)
                return set.Contains(key) ? Changed : Unchanged;
            return Unchanged;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Converts a bool to a ✓/✕ glyph so status is not conveyed by color alone
    /// (red/green dots are indistinguishable for red-green color-blind users).
    /// </summary>
    public class BoolToGlyphConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b ? "✓" : "✕";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Returns red for true (stale/problem), accent otherwise. For value displays whose
    /// health is tracked by a separate bool (e.g. last-PING age).
    /// </summary>
    public class BoolToWarnBrushConverter : IValueConverter
    {
        private static readonly SolidColorBrush Warn   = new(Color.FromRgb(0xEF, 0x44, 0x44));
        private static readonly SolidColorBrush Normal = new(Color.FromRgb(0xF1, 0x3C, 0xA3));

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b ? Warn : Normal;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Colors a console log line by severity: errors red, warnings amber, debug muted,
    /// everything else the normal console foreground.
    /// </summary>
    public class LogLineBrushConverter : IValueConverter
    {
        private static readonly SolidColorBrush ErrorBrush  = new(Color.FromRgb(0xEF, 0x44, 0x44));
        private static readonly SolidColorBrush WarnBrush   = new(Color.FromRgb(0xFF, 0xD6, 0x33));
        private static readonly SolidColorBrush DebugBrush  = new(Color.FromRgb(0x5E, 0x71, 0x82));
        private static readonly SolidColorBrush NormalBrush = new(Color.FromRgb(0xB8, 0xCE, 0xD4));

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not string line) return NormalBrush;
            if (line.Contains("[ERROR]") || line.Contains("Error") || line.Contains("failed", StringComparison.OrdinalIgnoreCase))
                return ErrorBrush;
            if (line.Contains("[WARN]"))
                return WarnBrush;
            if (line.Contains("[DEBUG]"))
                return DebugBrush;
            return NormalBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Returns red when error count > 0, accent purple otherwise.
    /// </summary>
    public class ErrorCountBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            long count = value is long l ? l : 0;
            return count > 0
                ? new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44))
                : new SolidColorBrush(Color.FromRgb(0xF1, 0x3C, 0xA3));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
