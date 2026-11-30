using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace MovieRecSystem
{
    public class Program
    {
        public static void Main(string[] args)
        {
            int port = 8080;
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string projectRoot = Directory.Exists(Path.Combine(baseDir, "public"))
                ? baseDir
                : Directory.GetCurrentDirectory();

            string dataDir = Path.Combine(projectRoot, "data");
            string publicDir = Path.Combine(projectRoot, "public");
            bool openBrowser = false;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Length)
                {
                    int p;
                    if (int.TryParse(args[i + 1], out p) && p > 0 && p < 65536) port = p;
                    i++;
                }
                else if (args[i] == "--data-dir" && i + 1 < args.Length)
                {
                    dataDir = args[i + 1];
                    i++;
                }
                else if (args[i] == "--public-dir" && i + 1 < args.Length)
                {
                    publicDir = args[i + 1];
                    i++;
                }
                else if (args[i] == "--open")
                {
                    openBrowser = true;
                }
            }

            DataStore store = new DataStore(dataDir);
            AuthService auth = new AuthService();
            RecommendationEngine recEngine = new RecommendationEngine(store);
            ApiServer server = new ApiServer(store, auth, recEngine, publicDir);

            server.Start(port);

            string url = string.Format("http://localhost:{0}/", port);
            Console.WriteLine("============================================================");
            Console.WriteLine("  Online Movie Recommendation System (CineRec)");
            Console.WriteLine("  Server running at: " + url);
            Console.WriteLine("  Data Directory   : " + Path.GetFullPath(dataDir));
            Console.WriteLine("  Public Directory : " + Path.GetFullPath(publicDir));
            Console.WriteLine("  Demo User        : swarnava@cinerec.local / User@123");
            Console.WriteLine("  Demo Admin       : admin@cinerec.local / Admin@123");
            Console.WriteLine("  Press Ctrl+C to stop.");
            Console.WriteLine("============================================================");

            if (openBrowser)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch { }
            }

            ManualResetEvent quitEvent = new ManualResetEvent(false);
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                quitEvent.Set();
            };

            quitEvent.WaitOne();
            Console.WriteLine("Shutting down server...");
            server.Stop();
        }
    }
}
