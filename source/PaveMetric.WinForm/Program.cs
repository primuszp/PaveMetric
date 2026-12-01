using System;
using System.Windows.Forms;

namespace PaveMetric
{
    static class Program
    {
        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var main = new MainForm();
            if (args.Length == 1) main.Shown += (s, e) => main.OpenProjectFile(args[0]);
            Application.Run(main);
        }
    }
}