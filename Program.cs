namespace ERSoftSMSBox
{
    internal static class Program
    {
        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Contains("--unregister-startup", StringComparer.OrdinalIgnoreCase))
            {
                ContinuousRunSupport.ConfigureAsync(false, Application.ExecutablePath).GetAwaiter().GetResult();
                return;
            }
            bool background = args.Contains("--background", StringComparer.OrdinalIgnoreCase);
            if (background && !args.Contains("--updated",StringComparer.OrdinalIgnoreCase) && ContinuousRunSupport.IsUpdatePaused()) return;
            string instanceName=@"Local\ERSoftSMSBox-" + System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
            using EventWaitHandle activation=new(false,EventResetMode.AutoReset,instanceName+"-Activate");
            using Mutex instance = new(true, instanceName, out bool first);
            if (!first){if(!background)activation.Set();return;}
            // Keep a copy of the user's templates and settings from before this version first ran.
            Messaging.UserDataBackup.SnapshotOnVersionChange(Messaging.UserDataBackup.DefaultDirectory, AppVersion.Current, DateTime.Now);
            // To customize application configuration such as set high DPI settings or default font,
            // see https://aka.ms/applicationconfiguration.
            ApplicationConfiguration.Initialize();
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            DevExpress.LookAndFeel.UserLookAndFeel.Default.SetSkinStyle("Office 2019 Colorful");
            if (!background && !args.Contains("--updated",StringComparer.OrdinalIgnoreCase))
            {
                using StartupSplash splash = new();
                if (splash.ShowDialog() != DialogResult.OK)
                {
                    return;
                }
            }
            // The installed app reconnects to the saved EVDUNYASI database and uses the built-in Eyfelsoft SMS service.
            using Form1 main=new() { ConnectDatabaseOnStartup = true, StartInBackground = background, ShowInTaskbar = !background };
            RegisteredWaitHandle? activationWait=null;
            main.Shown+=(_,_)=>activationWait=ThreadPool.RegisterWaitForSingleObject(activation,(_,_)=>
            {
                if(main.IsDisposed||!main.IsHandleCreated)return;
                try{main.BeginInvoke(new Action(main.ActivateFromLaunch));}catch(InvalidOperationException){}
            },null,Timeout.Infinite,false);
            main.Shown += (_,_)=>ContinuousRunSupport.ResumeAfterUpdate();
            Application.Run(main);
            activationWait?.Unregister(null);
            instance.ReleaseMutex();
        }
    }
}
