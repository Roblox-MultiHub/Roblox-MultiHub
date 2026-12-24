using System;
using System.Threading;
using System.Windows.Forms;

namespace RobloxMultiHub
{
    static class Program
    {
        static Mutex single;

        [STAThread]
        static void Main(string[] args)
        {
            System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072;   // TLS 1.2 for Discord and Roblox
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { OnCrash(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { OnCrash(e.ExceptionObject as Exception); };

            // The RAM cleaner runs as a separate administrator copy of this exe without any window.
            int helper = Array.IndexOf(args, "--memhelper");
            if (helper >= 0 || Array.IndexOf(args, "--memclean") >= 0)
            {
                try
                {
                    int dd = Array.IndexOf(args, "--datadir");
                    Store.Init(dd >= 0 && dd + 1 < args.Length ? args[dd + 1] : null);
                    int parent;
                    if (helper >= 0 && helper + 1 < args.Length && int.TryParse(args[helper + 1], out parent)) MemClean.RunHelper(parent);
                    else if (helper < 0) MemClean.RunOnce();
                }
                catch (Exception ex) { Log.Error("memory cleaner", ex); }
                return;
            }

            // Two copies of this app would fight over the Roblox lock, so only allow one.
            bool created;
            single = new Mutex(true, "RobloxMultiHub_SingleInstance_v1", out created);
            if (!created)
            {
                MessageBox.Show("Roblox MultiHub is already running. Look for it in your taskbar.", "Roblox MultiHub", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Store.Init();
            Lang.Init();
            Theme.Set(Store.Settings.Theme != "Light");
            if (!Unlock()) return;

            bool minimized = Array.IndexOf(args, "--minimized") >= 0;
            Application.Run(new MainForm(minimized));
            MultiInstance.Stop();
            GC.KeepAlive(single);
        }

        static bool Unlock()
        {
            try
            {
                if (Store.AccountsFileIsPasswordProtected())
                {
                    while (true)
                    {
                        string pw = Dialogs.AskPassword(null, "Roblox MultiHub - unlock", "Enter the password of your accounts file:", false);
                        if (pw == null) return false;
                        string err = Store.LoadAccounts(pw);
                        if (err == null) { if (Store.Accounts.Count == 0) OfferRestore("Your account list is empty.", pw); return true; }
                        if (OfferRestore("Your accounts file is damaged.", pw)) return true;
                        MessageBox.Show(err, "Roblox MultiHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                string problem = Store.LoadAccounts(null);
                if (problem == null) { if (Store.Accounts.Count == 0) OfferRestore("Your account list is empty.", null); return true; }
                if (OfferRestore(problem, null)) return true;
                DialogResult r = MessageBox.Show(problem + "\r\n\r\nStart with an EMPTY account list? This does not restore anything (a copy of the old file is kept).\r\n\r\nYES = start empty\r\nNO = quit, change nothing",
                    "Roblox MultiHub", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (r == DialogResult.Yes) { Store.StartFresh(); return true; }
                return false;
            }
            catch (Exception ex)
            {
                OnCrash(ex);
                return false;
            }
        }

        static bool OfferRestore(string why, string password)
        {
            int n;
            string backup = Store.FindBackup(password, out n);
            if (backup == null) return false;
            DialogResult r = MessageBox.Show(why + "\r\n\r\nA backup from " + System.IO.File.GetLastWriteTime(backup).ToString("g") + " with " + n
                + " account(s) was found. Restore it?", "Roblox MultiHub", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            return r == DialogResult.Yes && Store.Restore(backup, password) == null;
        }

        static void OnCrash(Exception ex)
        {
            try
            {
                if (ex != null) Log.Error("UNHANDLED", ex);
                MessageBox.Show("Something went wrong:\r\n\r\n" + (ex == null ? "unknown error" : ex.Message)
                    + "\r\n\r\nDetails are in log.txt (Settings > Open data folder). The app keeps running if it can.",
                    "Roblox MultiHub", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception) { }
        }
    }
}
