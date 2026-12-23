using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZenTimings.Localization;

namespace ZenTimings.Helpers
{
    /// <summary>What the user chose to send with a debug report.</summary>
    internal sealed class DebugReportSubmission
    {
        public string Report { get; set; }
        public string Description { get; set; }
        public string Email { get; set; }
        /// <summary>PNG bytes of the main window, or null to send no screenshot.</summary>
        public byte[] ScreenshotPng { get; set; }
    }

    /// <summary>The server refused a report; the message is fit to show to the user.</summary>
    internal sealed class DebugReportException : Exception
    {
        public DebugReportException(string message) : base(message) { }
    }

    /// <summary>
    /// Uploads a debug report to the report endpoint (a Cloudflare Worker on zentimings.com) as multipart/form-data.
    /// The Worker answers with JSON: {"id":"..."} on success, {"error":"..."} otherwise.
    /// </summary>
    internal static class DebugReportSender
    {
        public const string Endpoint = "https://zentimings.com/api/debug-report";

        // Keep in sync with the limits in the Worker.
        public const int MaxDescriptionLength = 4000;
        public const int MaxEmailLength = 254;

        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        private static string AppVersion
        {
            get
            {
                var attr = (AssemblyFileVersionAttribute)Attribute.GetCustomAttribute(
                    Assembly.GetExecutingAssembly(), typeof(AssemblyFileVersionAttribute), false);
                return attr?.Version ?? "0.0.0.0";
            }
        }

#if BETA
        private const string BuildChannel = "beta";
#else
        private const string BuildChannel = "release";
#endif

        /// <summary>Sends the report and returns the reference ID the server assigned to it.</summary>
        public static async Task<string> SendAsync(DebugReportSubmission submission, CancellationToken cancellationToken)
        {
            using (var content = new MultipartFormDataContent())
            {
                AddPart(content, new StringContent(AppVersion, Encoding.UTF8), "appVersion");
                AddPart(content, new StringContent(BuildChannel, Encoding.UTF8), "channel");
                AddPart(content, new StringContent(submission.Description ?? "", Encoding.UTF8), "description");
                AddPart(content, new StringContent(submission.Email ?? "", Encoding.UTF8), "email");

                // Gzipped: the hex dumps in the report compress several times over.
                var report = new ByteArrayContent(Gzip(Encoding.UTF8.GetBytes(submission.Report ?? "")));
                report.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
                AddPart(content, report, "report", "debug-report.txt.gz");

                if (submission.ScreenshotPng != null && submission.ScreenshotPng.Length > 0)
                {
                    var screenshot = new ByteArrayContent(submission.ScreenshotPng);
                    screenshot.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                    AddPart(content, screenshot, "screenshot", "screenshot.png");
                }

                using (var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = content })
                {
                    request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ZenTimings", AppVersion));
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                    using (var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false))
                    {
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                        if (!response.IsSuccessStatusCode)
                        {
                            if ((int)response.StatusCode == 429)
                                throw new DebugReportException(UiText.Get("ReportRateLimit"));

                            throw new DebugReportException(
                                ReadJsonString(body, "error") ?? UiText.Format("ReportServerError", (int)response.StatusCode));
                        }

                        string id = ReadJsonString(body, "id");
                        if (string.IsNullOrEmpty(id))
                            throw new DebugReportException(UiText.Get("ReportUnexpectedResponse"));

                        return id;
                    }
                }
            }
        }

        // .NET Framework writes name=value unquoted (and adds filename*=), which the Worker's multipart
        // parser rejects as a part without a name. Write the quoted form browsers send instead.
        private static void AddPart(MultipartFormDataContent content, HttpContent part, string name, string fileName = null)
        {
            var disposition = new ContentDispositionHeaderValue("form-data") { Name = "\"" + name + "\"" };
            if (fileName != null)
                disposition.FileName = "\"" + fileName + "\"";
            part.Headers.ContentDisposition = disposition;
            content.Add(part);
        }

        private static byte[] Gzip(byte[] data)
        {
            using (var output = new MemoryStream())
            {
                using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
                    gzip.Write(data, 0, data.Length);
                return output.ToArray();
            }
        }

        // The responses are tiny, flat objects with plain string values, so a regex is enough here.
        private static string ReadJsonString(string json, string name)
        {
            if (string.IsNullOrEmpty(json))
                return null;

            var match = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return match.Success ? Regex.Unescape(match.Groups[1].Value) : null;
        }
    }

    /// <summary>One report kept by <see cref="SentReportArchive"/>.</summary>
    internal sealed class SentReportEntry
    {
        public string Id { get; set; }
        public DateTime SentAt { get; set; }
        public string Folder { get; set; }

        /// <summary>The ZenTimings version the report was made with, read from its first line; empty when unknown.</summary>
        public string AppVersion { get; set; }

        /// <summary>Whether the report-info file could be read.</summary>
        public bool HasInfo { get; set; }

        /// <summary>The email the user gave, empty for none.</summary>
        public string Email { get; set; }

        /// <summary>The description the user wrote (it carries the error), empty for none.</summary>
        public string Description { get; set; }

        /// <summary>The first non-empty line of the description, for the list.</summary>
        public string DescriptionLine { get; set; }

        public bool HasScreenshot { get; set; }

        /// <summary>Size in bytes of the saved report text, -1 when missing.</summary>
        public long ReportSize { get; set; }

        /// <summary>Size in bytes of the saved screenshot, 0 when there is none.</summary>
        public long ScreenshotSize { get; set; }

        public string SentAtText => SentAt.ToString("g", CultureInfo.CurrentCulture);
    }

    /// <summary>
    /// Keeps a copy of each report sent, so the user can find the reference ID and what was sent with it: a folder
    /// per report under "Sent Reports" next to the executable (the app is portable), or under
    /// %LOCALAPPDATA%\ZenTimings when that folder isn't writable.
    /// </summary>
    internal static class SentReportArchive
    {
        public const string FolderName = "Sent Reports";
        public const string ReportFileName = "debug-report.txt";
        public const string InfoFileName = "report-info.txt";
        public const string ScreenshotFileName = "screenshot.png";

        private const string TimestampFormat = "yyyy-MM-dd_HH-mm-ss";

        private static IEnumerable<string> Roots()
        {
            yield return AppDomain.CurrentDomain.BaseDirectory;
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZenTimings");
        }

        /// <summary>The reports kept in either location, newest first.</summary>
        public static List<SentReportEntry> List()
        {
            var entries = new List<SentReportEntry>();
            foreach (string root in Roots())
            {
                string archive = Path.Combine(root, FolderName);
                if (!Directory.Exists(archive))
                    continue;

                string[] folders;
                try
                {
                    folders = Directory.GetDirectories(archive);
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (string folder in folders)
                {
                    SentReportEntry entry = Parse(folder);
                    if (entry != null)
                        entries.Add(entry);
                }
            }

            entries.Sort((a, b) => b.SentAt.CompareTo(a.SentAt));
            return entries;
        }

        /// <summary>Removes the local copy of a report. The report already sent to the server is not affected.</summary>
        public static void Delete(SentReportEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Folder))
                return;

            // Only folders directly inside a "Sent Reports" folder of ours
            string full = Path.GetFullPath(entry.Folder).TrimEnd(Path.DirectorySeparatorChar);
            string parent = Path.GetDirectoryName(full);
            bool known = false;
            foreach (string root in Roots())
            {
                string archive = Path.GetFullPath(Path.Combine(root, FolderName)).TrimEnd(Path.DirectorySeparatorChar);
                if (string.Equals(parent, archive, StringComparison.OrdinalIgnoreCase))
                    known = true;
            }

            if (!known)
                throw new IOException(full);

            if (Directory.Exists(full))
                Directory.Delete(full, true);
        }

        // Folder names are "<yyyy-MM-dd_HH-mm-ss>_<reference ID>", see Save
        private static SentReportEntry Parse(string folder)
        {
            string name = Path.GetFileName(folder);
            if (name.Length <= TimestampFormat.Length + 1 || name[TimestampFormat.Length] != '_')
                return null;

            DateTime sentAt;
            if (!DateTime.TryParseExact(name.Substring(0, TimestampFormat.Length), TimestampFormat,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out sentAt))
                return null;

            var entry = new SentReportEntry
            {
                Id = name.Substring(TimestampFormat.Length + 1),
                SentAt = sentAt,
                Folder = folder,
                AppVersion = ReadAppVersion(folder),
                HasScreenshot = File.Exists(Path.Combine(folder, ScreenshotFileName)),
                ReportSize = SizeOf(Path.Combine(folder, ReportFileName)),
                ScreenshotSize = Math.Max(0, SizeOf(Path.Combine(folder, ScreenshotFileName))),
                Description = "",
                Email = "",
                DescriptionLine = "",
            };
            ReadInfo(entry);
            return entry;
        }

        private static long SizeOf(string file)
        {
            try
            {
                var info = new FileInfo(file);
                return info.Exists ? info.Length : -1;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        // The report-info file written by BuildInfo: "Email:" line (when given), then "Description:" and the text
        private static void ReadInfo(SentReportEntry entry)
        {
            try
            {
                string file = Path.Combine(entry.Folder, InfoFileName);
                if (!File.Exists(file))
                    return;

                string[] lines = File.ReadAllLines(file, Encoding.UTF8);
                entry.HasInfo = true;

                var description = new StringBuilder();
                bool inDescription = false;
                foreach (string line in lines)
                {
                    if (inDescription)
                    {
                        description.AppendLine(line);
                    }
                    else if (line.StartsWith("Description:", StringComparison.Ordinal))
                    {
                        inDescription = true;
                    }
                    else if (line.StartsWith("Email:", StringComparison.Ordinal))
                    {
                        entry.Email = line.Substring("Email:".Length).Trim();
                    }
                }

                string text = description.ToString().Trim();
                if (text == "(none)")
                    text = "";

                entry.Description = text;
                foreach (string line in text.Split('\n'))
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length > 0)
                    {
                        entry.DescriptionLine = trimmed;
                        break;
                    }
                }
            }
            catch (Exception)
            {
                // The entry stays listed without its details
            }
        }

        // The first line of a report is "<product> <version> Debug Report", see DebugReportGenerator.ProductHeader
        private static string ReadAppVersion(string folder)
        {
            try
            {
                string file = Path.Combine(folder, ReportFileName);
                if (!File.Exists(file))
                    return "";

                using (var reader = new StreamReader(file, Encoding.UTF8))
                {
                    string line = reader.ReadLine();
                    if (line == null)
                        return "";

                    Match match = Regex.Match(line, @"^\s*\S+\s+(\S+)\s+Debug Report");
                    if (!match.Success)
                        return "";

                    // "1.2.3+abc1234": the part after '+' is the git hash
                    string version = match.Groups[1].Value;
                    int plus = version.IndexOf('+');
                    return plus >= 0 ? version.Substring(0, plus) : version;
                }
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>
        /// Saves the report, the screenshot (when sent) and a summary with the reference ID.
        /// </summary>
        /// <returns>The folder the copy is in.</returns>
        /// <exception cref="IOException">Neither location could be written.</exception>
        public static string Save(string referenceId, DebugReportSubmission submission)
        {
            DateTime sentAt = DateTime.Now;
            string name = sentAt.ToString(TimestampFormat, CultureInfo.InvariantCulture) + "_" + SafeName(referenceId);

            Exception lastError = null;
            foreach (string root in new[]
            {
                AppDomain.CurrentDomain.BaseDirectory,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZenTimings"),
            })
            {
                try
                {
                    string folder = Path.Combine(root, FolderName, name);
                    Directory.CreateDirectory(folder);

                    File.WriteAllText(Path.Combine(folder, ReportFileName), submission.Report ?? "", Encoding.UTF8);
                    if (submission.ScreenshotPng != null && submission.ScreenshotPng.Length > 0)
                        File.WriteAllBytes(Path.Combine(folder, ScreenshotFileName), submission.ScreenshotPng);
                    File.WriteAllText(Path.Combine(folder, InfoFileName), BuildInfo(referenceId, sentAt, submission), Encoding.UTF8);

                    return folder;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }

            throw new IOException(UiText.Format("ReportCopySaveFailed", lastError?.Message), lastError);
        }

        private static string BuildInfo(string referenceId, DateTime sentAt, DebugReportSubmission submission)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Reference ID: {referenceId}");
            sb.AppendLine($"Sent:         {sentAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"Screenshot:   {(submission.ScreenshotPng != null && submission.ScreenshotPng.Length > 0 ? "screenshot.png" : "not sent")}");
            if (!string.IsNullOrEmpty(submission.Email))
                sb.AppendLine($"Email:        {submission.Email}");
            sb.AppendLine();
            sb.AppendLine("Description:");
            sb.AppendLine(string.IsNullOrEmpty(submission.Description) ? "(none)" : submission.Description);
            return sb.ToString();
        }

        private static string SafeName(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "report";

            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(text.Length);
            foreach (char ch in text)
                sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
            return sb.ToString();
        }
    }
}
