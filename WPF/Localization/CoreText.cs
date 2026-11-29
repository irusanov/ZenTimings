using System;
using System.Diagnostics;
using System.Globalization;
using ZenStates.Core;
using ZenStates.Core.Hardware;
using ZenStates.Core.Hardware.Apob;

namespace ZenTimings.Localization
{
    /// <summary>
    /// User-facing texts for what ZenStates-Core reports: errors (<see cref="CoreStatus"/>, keys Core.&lt;Name&gt;),
    /// initialization stages (<see cref="CoreInitStage"/>, keys CoreStage.&lt;Name&gt;) and BCLK measurement results
    /// (<see cref="BclkStatus"/>, keys BclkStatus.&lt;Name&gt;). An error is shown in the chosen language when it has a
    /// translation, else with the English text of the core, so English output stays exactly what the core says.
    /// </summary>
    internal static class CoreText
    {
        internal const string CoreKeyPrefix = "Core.";
        internal const string StageKeyPrefix = "CoreStage.";
        internal const string BclkKeyPrefix = "BclkStatus.";

        /// <summary>The text to show for an exception: translated when it is a <see cref="CoreException"/>, else its message.</summary>
        internal static string For(Exception exception)
        {
            if (exception == null)
                return string.Empty;

            return exception is CoreException core
                ? For(core.Status, core.Args, core.Message)
                : exception.Message;
        }

        /// <summary>
        /// The text of <paramref name="status"/> with its <paramref name="args"/>; <paramref name="englishFallback"/> (the
        /// English text of the core) when the status is None, has no translation, or the translation doesn't fit the arguments.
        /// </summary>
        internal static string For(CoreStatus status, object[] args, string englishFallback)
        {
            if (status == CoreStatus.None)
                return englishFallback ?? string.Empty;

            string format = UiText.TryGetTranslation(CoreKeyPrefix + status);
            if (format == null)
                return englishFallback ?? UiText.Format(CoreKeyPrefix + status, args ?? new object[0]);

            try
            {
                return string.Format(CultureInfo.CurrentCulture, format, args ?? new object[0]);
            }
            catch (FormatException ex)
            {
                Debug.WriteLine($"Localization: text '{CoreKeyPrefix}{status}' does not fit its arguments: {ex.Message}");
                return englishFallback ?? format;
            }
        }

        /// <summary>Why the APOB is not (fully) available, null when there is no error.</summary>
        internal static string For(Apob apob)
        {
            if (apob == null || apob.ErrorReason == null)
                return null;

            return For(apob.ErrorStatus, apob.ErrorArgs, apob.ErrorReason);
        }

        /// <summary>Why an APCB could not be (fully) parsed, null when there is no error.</summary>
        internal static string For(ApcbBlob blob)
        {
            if (blob == null || blob.Error == null)
                return null;

            return For(blob.ErrorStatus, blob.ErrorArgs, blob.Error);
        }

        /// <summary>The splash screen text of an initialization stage; the detail (English, from the core) is appended as is.</summary>
        internal static string For(CoreInitStage stage, string detail)
        {
            string text = UiText.Get(StageKeyPrefix + stage);
            return string.IsNullOrEmpty(detail) ? text : text + ", " + detail;
        }

        /// <summary>The text of a BCLK measurement result.</summary>
        internal static string For(BclkStatus status)
        {
            return UiText.Get(BclkKeyPrefix + status);
        }
    }
}
