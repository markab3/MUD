using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;

namespace MUD.Core.Modules
{
    /// <summary>
    /// Runs `executable --describe` with a timeout and an output limit; never connects to core (D67). It only runs the process and hands back
    /// the text: reading the answer is <see cref="ModuleDescription.Parse"/>. Used by <see cref="ModuleScanner"/> (the modules directory) and
    /// <see cref="HandOverPlanner"/> (a new release's folder).
    /// </summary>
    internal sealed class ModuleDescriber
    {
        private readonly ModuleSupervisorOptions _options;
        private readonly Action<string> _log;

        public ModuleDescriber(ModuleSupervisorOptions options, Action<string> log)
        {
            _options = options;
            _log = log;
        }

        public bool Run(string name, string executablePath, string directory, out string output, out string failure)
        {
            output = null;
            failure = null;
            var startInfo = new ProcessStartInfo(executablePath)
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            startInfo.ArgumentList.Add("--describe");
            ModuleProcessSupport.ApplyCleanEnvironment(startInfo);

            Process process;
            try { process = Process.Start(startInfo); }
            catch (Exception ex)
            {
                failure = "the executable could not be run for --describe: " + ex.Message;
                return false;
            }

            using (process)
            {
                try { process.StandardInput.Close(); } catch (Exception) { }
                var buffer = new StringBuilder();
                bool tooMuch = false;
                Task reader = Task.Run(() =>
                {
                    var chunk = new char[4096];
                    int count;
                    try
                    {
                        while ((count = process.StandardOutput.Read(chunk, 0, chunk.Length)) > 0)
                        {
                            buffer.Append(chunk, 0, count);
                            if (buffer.Length > _options.DescribeMaxOutputCharacters)
                            {
                                tooMuch = true;
                                try { process.Kill(true); } catch (Exception) { }
                                return;
                            }
                        }
                    }
                    catch (Exception) { }
                });
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) { _log("[module:" + name + " --describe] " + e.Data); } };
                process.BeginErrorReadLine();

                if (!process.WaitForExit((int)_options.DescribeTimeout.TotalMilliseconds))
                {
                    try { process.Kill(true); } catch (Exception) { }
                    reader.Wait(TimeSpan.FromSeconds(1));
                    failure = tooMuch
                        ? "--describe printed more than " + _options.DescribeMaxOutputCharacters + " characters"
                        : "--describe did not finish within " + _options.DescribeTimeout.TotalSeconds + " s";
                    return false;
                }
                reader.Wait(TimeSpan.FromSeconds(2));
                if (tooMuch)
                {
                    failure = "--describe printed more than " + _options.DescribeMaxOutputCharacters + " characters";
                    return false;
                }
                if (process.ExitCode != 0)
                {
                    failure = "--describe exited with code " + process.ExitCode;
                    return false;
                }
                output = buffer.ToString();
                return true;
            }
        }
    }
}
