using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MUD.Core.Usage
{
    /// <summary>
    /// Reads the usage log file (one JSON object per line) that the usage cron job appends to. Core only reads it: it never writes the file
    /// and knows nothing of the login the job uses. The job appends while this reads, so the last line may be half written; any line that is not a
    /// complete sample is skipped. Only the tail of the file is read, at most <see cref="MaxBytes"/> bytes and <see cref="MaxLines"/> lines
    /// (30 days at one sample every 3 minutes is about 14,400 lines). It reads on each call and keeps nothing: the file is small and the page asks once a minute.
    /// </summary>
    public sealed class FileUsageLog : IUsageLog
    {
        public const int MaxLines = 20000;
        public const long MaxBytes = 4L * 1024 * 1024;

        private readonly string _path;

        /// <param name="path">Absolute path of the log; null or blank means no log is configured.</param>
        public FileUsageLog(string path)
        {
            _path = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        }

        public UsageReport Read(TimeSpan window, double now)
        {
            if (_path == null) { return UsageReport.NotConfigured(); }
            return UsageReport.Build(ReadTail(), window, now);
        }

        private List<UsageSample> ReadTail()
        {
            var samples = new List<UsageSample>();
            string text;
            bool cutAtStart;
            try
            {
                using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0, stream.Length - MaxBytes);
                    cutAtStart = start > 0;
                    stream.Seek(start, SeekOrigin.Begin);
                    var buffer = new byte[stream.Length - start];
                    int read = 0;
                    while (read < buffer.Length)
                    {
                        int n = stream.Read(buffer, read, buffer.Length - read);
                        if (n <= 0) { break; }
                        read += n;
                    }
                    text = Encoding.UTF8.GetString(buffer, 0, read);
                }
            }
            catch (FileNotFoundException) { return samples; }
            catch (DirectoryNotFoundException) { return samples; }

            string[] lines = text.Split('\n');
            int first = cutAtStart ? 1 : 0;   // when the read began inside the file, the first piece is the end of a line we did not get
            int from = Math.Max(first, lines.Length - MaxLines);
            for (int i = from; i < lines.Length; i++)
            {
                if (UsageSample.TryParse(lines[i], out UsageSample sample)) { samples.Add(sample); }
            }
            return samples;
        }
    }
}
