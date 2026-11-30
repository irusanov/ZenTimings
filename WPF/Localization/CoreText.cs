using System;
using System.Diagnostics;
using System.Globalization;
using ZenStates.Core;
using ZenStates.Core.Drivers;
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

        internal const string IODriverKeyPrefix = "IODriver.";
        internal const string IODriverFeatureKeyPrefix = "IODriverFeature.";
        internal const string IODriverStartTypeKeyPrefix = "IODriverStartType.";

        /// <summary>
        /// The I/O driver diagnosis as one text: headline, suggested fix and the details (which stay English, they are
        /// technical). When neither the headline nor the fix has a translation it is the core's own English text,
        /// <see cref="IODriverDiagnosis.ToMessage"/>, unchanged.
        /// </summary>
        internal static string For(IODriverDiagnosis diagnosis, bool includeDetails = true)
        {
            if (diagnosis == null)
                return string.Empty;

            string headline = TranslateIODriver(diagnosis.HeadlineCode, diagnosis.HeadlineArgs);
            string fix = string.IsNullOrEmpty(diagnosis.Fix) ? null : TranslateIODriver(diagnosis.FixCode, diagnosis.FixArgs);
            if (headline == null && fix == null)
                return diagnosis.ToMessage(includeDetails);

            headline = headline ?? diagnosis.Headline ?? string.Empty;
            fix = fix ?? diagnosis.Fix;

            string text = string.IsNullOrEmpty(fix)
                ? headline
                : UiText.Format("IODriverHeadlineAndFix", headline, fix);

            if (includeDetails && diagnosis.Details.Count > 0)
            {
                var lines = new System.Text.StringBuilder();
                foreach (string line in diagnosis.Details)
                {
                    if (lines.Length > 0)
                        lines.Append('\n');
                    lines.Append(UiText.Format("IODriverDetailLine", line));
                }

                text = UiText.Format("IODriverTextAndDetails", text, lines.ToString());
            }

            return text;
        }

        /// <summary>
        /// What is lost without the I/O driver, as the clause that completes "Without the driver, ...";
        /// <paramref name="englishFallback"/> (the core's English clause) when it has no translation.
        /// </summary>
        internal static string ForLostFeatures(IODriverFeature features, string englishFallback)
        {
            return UiText.TryGetTranslation(FeatureKey(features)) ?? englishFallback;
        }

        /// <summary>The key of a set of lost features: IODriverFeature. and the names of its flags in bit order.</summary>
        internal static string FeatureKey(IODriverFeature features)
        {
            var name = new System.Text.StringBuilder(IODriverFeatureKeyPrefix);
            foreach (IODriverFeature flag in Enum.GetValues(typeof(IODriverFeature)))
            {
                if (flag != IODriverFeature.None && (features & flag) == flag)
                    name.Append(flag);
            }

            return name.ToString();
        }

        // The translated text of a diagnosis code, null when there is none (or it does not fit its arguments)
        private static string TranslateIODriver(IODriverMessage code, object[] args)
        {
            if (code == IODriverMessage.None)
                return null;

            string format = UiText.TryGetTranslation(IODriverKeyPrefix + code);
            if (format == null)
                return null;

            object[] values = new object[args?.Length ?? 0];
            for (int i = 0; i < values.Length; i++)
                values[i] = IODriverArgument(args[i]);

            try
            {
                return string.Format(CultureInfo.CurrentCulture, format, values);
            }
            catch (FormatException ex)
            {
                Debug.WriteLine($"Localization: text '{IODriverKeyPrefix}{code}' does not fit its arguments: {ex.Message}");
                return null;
            }
        }

        // Arguments of the diagnosis codes as text: a start type or lost features by their keys, a Win32 error with
        // the system's description of it; names (strings) as they are.
        private static object IODriverArgument(object value)
        {
            if (value is IODriverFeature features)
                return UiText.TryGet(FeatureKey(features)) ?? features.ToString();

            if (value is IODriverStartType startType)
            {
                return Enum.IsDefined(typeof(IODriverStartType), startType)
                    ? UiText.Get(IODriverStartTypeKeyPrefix + startType)
                    : UiText.Format(IODriverStartTypeKeyPrefix + "Unknown", (int)startType);
            }

            if (value is int win32Error)
            {
                string description;
                try
                {
                    description = new System.ComponentModel.Win32Exception(win32Error).Message;
                }
                catch
                {
                    description = UiText.Get("UnknownError");
                }

                return UiText.Format("Win32ErrorDescription", description, win32Error);
            }

            return value;
        }
    }
}
