using System;
using System.IO;
using System.Text;

namespace InstallCalculadoraRtc.Core.Logging
{
    public interface ILogger
    {
        void Info(string message);
        void Warn(string message);
        void Error(string message, Exception ex = null);
    }

    public class FileLogger : ILogger
    {
        private readonly string _logDirectory;
        private readonly string _filePrefix;
        private readonly Action<string> _consoleMirror;
        private readonly object _sync = new object();

        public FileLogger(string logDirectory, string filePrefix = "rtc", Action<string> consoleMirror = null)
        {
            _logDirectory = logDirectory;
            _filePrefix = string.IsNullOrWhiteSpace(filePrefix) ? "rtc" : filePrefix;
            _consoleMirror = consoleMirror;
        }

        public void Info(string message)
        {
            Write("INFO", message);
        }

        public void Warn(string message)
        {
            Write("WARN", message);
        }

        public void Error(string message, Exception ex = null)
        {
            string fullMessage = ex == null ? message : message + " | " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace;
            Write("ERROR", fullMessage);
        }

        private void Write(string level, string message)
        {
            string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}", DateTime.Now, level, message);

            lock (_sync)
            {
                try
                {
                    if (!Directory.Exists(_logDirectory))
                    {
                        Directory.CreateDirectory(_logDirectory);
                    }

                    string fileName = string.Format("{0}-{1:yyyy-MM-dd}.log", _filePrefix, DateTime.Now);
                    string fullPath = Path.Combine(_logDirectory, fileName);
                    File.AppendAllText(fullPath, line + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // Never crash caller on logging failure
                }

                if (_consoleMirror != null)
                {
                    try
                    {
                        _consoleMirror(line);
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
