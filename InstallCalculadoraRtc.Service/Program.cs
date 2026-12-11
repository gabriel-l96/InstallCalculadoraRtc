using System;
using System.Net;
using System.ServiceProcess;
using System.Threading;

namespace InstallCalculadoraRtc.Service
{
    internal static class Program
    {
        private static void Main(string[] args)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            string baseDir = ParseBaseDir(args);
            bool consoleMode = HasFlag(args, "--console") || Environment.UserInteractive;

            if (consoleMode)
            {
                ManualResetEvent exitEvent = new ManualResetEvent(false);
                Console.CancelKeyPress += (s, e) =>
                {
                    e.Cancel = true;
                    exitEvent.Set();
                };

                using (CalculadoraRtcWindowsService service = new CalculadoraRtcWindowsService(baseDir, Console.WriteLine))
                {
                    Console.WriteLine("Executando CalculadoraRtcService em modo console. Pressione Ctrl+C para encerrar.");
                    service.StartService(args);
                    exitEvent.WaitOne();
                    service.StopService();
                }
                return;
            }

            ServiceBase.Run(new ServiceBase[] { new CalculadoraRtcWindowsService(baseDir) });
        }

        private static string ParseBaseDir(string[] args)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--base-dir", StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }
            return null;
        }

        private static bool HasFlag(string[] args, string flag)
        {
            if (args == null) return false;
            foreach (string arg in args)
            {
                if (string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
