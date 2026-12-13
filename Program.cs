using LanppartVocal.Audio;
using LanppartVocal.Engine;

namespace LanppartVocal;

internal static class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);

    [STAThread]
    private static int Main(string[] args)
    {
        // Étape finale d'une mise à jour (lancée depuis le dossier d'attente) : rien d'autre ne démarre.
        if (args.Length >= 4 && args[0] == "--apply-update") return Updater.RunApplier(args);

        string profile = "default";
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--profile") profile = args[i + 1];

        if (args.Contains("--selftest")) return SelfTest();

        // Une seule instance par profil : relancer l'appli (raccourci du Bureau…) ré-affiche la fenêtre
        // cachée dans la zone de notification au lieu d'ouvrir un doublon (micro, ports réseau).
        using var single = new Mutex(false, @"Local\LanppartVocal-" + profile);
        bool owned;
        try { owned = single.WaitOne(0); }
        catch (AbandonedMutexException) { owned = true; } // instance précédente plantée
        if (!owned)
        {
            // Ce processus a été lancé par un clic : il cède son droit de premier plan à l'instance existante.
            AllowSetForegroundWindow(-1);
            if (EventWaitHandle.TryOpenExisting(MainForm.ShowEventName(profile), out var show)) using (show) show.Set();
            return 0;
        }

        ApplicationConfiguration.Initialize();
        var settings = AppSettings.Load(profile);
        // Mise à jour automatique au lancement (avant d'ouvrir le micro), sans rien demander.
        if ((profile == "default" || args.Contains("--allow-update")) && settings.CheckUpdates && !args.Contains("--no-update") && StartupUpdate.Run(args)) return 0;
        if (profile == "default") Updater.Cleanup();

        using (var engine = new VoiceEngine(settings))
        {
            engine.Start();
            Application.Run(new MainForm(engine, profile));
        }
        // « Redémarrer maintenant » : la nouvelle instance applique la version téléchargée
        // (le verrou d'instance unique est libéré avant, sinon elle se croirait en doublon).
        single.ReleaseMutex();
        if (MainForm.RestartRequested) Updater.Restart(args);
        return 0;
    }

    /// <summary>Diagnostic sans interface : ouvre les périphériques et affiche les périodes obtenues.</summary>
    private static int SelfTest()
    {
        var log = new System.Text.StringBuilder();
        void W(string s) { log.AppendLine(s); Console.WriteLine(s); }
        try
        {
            W("Micros :");
            foreach (var d in AudioDevices.List(true)) W($"  {(d.IsDefault ? "*" : " ")} {d.Name}");
            W("Sorties :");
            foreach (var d in AudioDevices.List(false)) W($"  {(d.IsDefault ? "*" : " ")} {d.Name}");

            foreach (bool excl in new[] { false, true })
            {
                W(excl ? "--- Mode EXCLUSIF ---" : "--- Mode partagé ---");
                long captured = 0, rendered = 0;
                using (var cap = new WasapiCapture(null, true, excl, s => Interlocked.Add(ref captured, s.Length)))
                using (var ren = new WasapiRender(null, true, excl, s => { s.Clear(); Interlocked.Add(ref rendered, s.Length); }))
                {
                    cap.Start();
                    ren.Start();
                    Thread.Sleep(500);
                    Interlocked.Exchange(ref captured, 0); Interlocked.Exchange(ref rendered, 0);
                    Thread.Sleep(2000);
                    foreach (var (label, info) in new[] { ("Capture", cap.Info), ("Rendu", ren.Info) })
                        W($"{label}: {info!.DeviceName} | {info.Format} | période {info.PeriodFrames} trames = {info.PeriodMs:F2} ms | tampon {info.BufferMs:F2} ms | exclusif: {info.Exclusive} | basse latence: {info.LowLatencyEngine}");
                    W($"File de sortie maintenue : {ren.QueueMs:F2} ms");
                    W($"Échantillons capturés en 2 s : {captured} (attendu ~96000) ; rendus : {rendered}");
                }
            }
            W($"RNNoise disponible : {NoiseSuppressor.IsAvailable()}");
        }
        catch (Exception ex) { W("ERREUR : " + ex); }
        // Program Files n'est pas accessible en écriture : le rapport va à côté des réglages.
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanppartVocal");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "selftest.txt"), log.ToString());
        return 0;
    }
}
