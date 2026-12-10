using System.Security.Cryptography;
using System.Text;
using ImageMagick;
using Microsoft.Win32;

static class Program
{
    const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();

        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;

        // Exe jei folder-e ache, shei folder-i watch hobe. Kono setup/question nai.
        var folder = Path.GetDirectoryName(exe)!;
        var id = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(folder.ToLowerInvariant())))[..8];

        // Ek folder-e ekta-i instance cholbe (alada folder-e alada copy dile alada cholbe).
        using var mutex = new Mutex(true, "WhatsAppPS_" + id, out bool first);
        if (!first) return;

        bool firstRun = RegisterStartup(id, exe);
        Application.Run(new TrayContext(folder, id, firstRun));
    }

    // Windows start holei auto cholar jonno. Exe move korle porer bar run korle path auto update hoy.
    static bool RegisterStartup(string id, string exe)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key == null) return false;
            var name = "WhatsAppPS_" + id;
            var value = "\"" + exe + "\"";
            var old = key.GetValue(name) as string;
            if (old == value) return false;
            key.SetValue(name, value);
            return old == null;
        }
        catch { return false; }
    }

    public static void RemoveStartup(string id)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            key?.DeleteValue("WhatsAppPS_" + id, false);
        }
        catch { }
    }
}

class TrayContext : ApplicationContext
{
    readonly string watch;
    readonly string id;
    readonly NotifyIcon icon;
    readonly System.Threading.Timer timer;
    readonly Dictionary<string, string> failed = new();
    int busy;

    public TrayContext(string folder, string id, bool firstRun)
    {
        watch = folder;
        this.id = id;

        var menu = new ContextMenuStrip();
        menu.Items.Add("Developed by Imranul Hoque Sabbir").Enabled = false;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open folder", null, (_, _) => System.Diagnostics.Process.Start("explorer.exe", "\"" + watch + "\""));
        menu.Items.Add("Stop auto-start & exit", null, (_, _) => { Program.RemoveStartup(this.id); Quit(); });
        menu.Items.Add("Exit", null, (_, _) => Quit());

        icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "WhatsApp to Photoshop",
            Visible = true,
            ContextMenuStrip = menu
        };

        icon.ShowBalloonTip(4000, "WhatsApp to Photoshop",
            firstRun
                ? "Ei folder-er sob webp/heic/avif chobi convert hobe. PC chalu holei eta auto cholbe."
                : "Auto convert cholche.",
            ToolTipIcon.Info);

        // Prothom scan 1 sec por (ager sob chobi), tarpor prottek 2 sec e (notun download).
        timer = new System.Threading.Timer(_ => Scan(), null, 1000, 2000);
    }

    void Quit()
    {
        timer.Dispose();
        icon.Visible = false;
        icon.Dispose();
        ExitThread();
    }

    void Scan()
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return;
        try
        {
            foreach (var f in Directory.GetFiles(watch))
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is not (".webp" or ".heic" or ".heif" or ".avif")) continue;

                var fi = new FileInfo(f);
                var sig = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                if (failed.TryGetValue(f, out var s) && s == sig) continue;

                // Download ekhono cholche hote pare - kichu khon opekkha
                if (DateTime.UtcNow - fi.LastWriteTimeUtc < TimeSpan.FromSeconds(1.5)) continue;

                try { Convert(f, ext); }
                catch (IOException) { /* file ekhono use hocche, porer tick-e abar try */ }
                catch (UnauthorizedAccessException) { }
                catch { failed[f] = sig; }
            }
        }
        catch { }
        finally { Interlocked.Exchange(ref busy, 0); }
    }

    void Convert(string file, string ext)
    {
        // File lock check: onno program ekhono likhle IOException dibe
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }

        var created = File.GetCreationTime(file);
        var modified = File.GetLastWriteTime(file);
        var name = Path.GetFileNameWithoutExtension(file);

        string? tmp = null;
        string dest;
        try
        {
            using (var img = new MagickImage(file))
            {
                img.AutoOrient();
                bool png = ext == ".webp" || img.HasAlpha;
                dest = Unique(watch, name, png ? ".png" : ".jpg");
                tmp = dest + ".tmp";
                if (!png) img.Quality = 95;
                img.Write(tmp, png ? MagickFormat.Png : MagickFormat.Jpeg);
            }

            if (!File.Exists(tmp) || new FileInfo(tmp).Length == 0) throw new Exception("convert failed");

            File.Move(tmp, dest);
            tmp = null;

            // Original-er date same rakha
            try
            {
                File.SetCreationTime(dest, created);
                File.SetLastWriteTime(dest, modified);
            }
            catch { }

            // Convert sofol hole-i original muche jabe (replace)
            File.Delete(file);
        }
        finally
        {
            if (tmp != null && File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { }
            }
        }
    }

    static string Unique(string dir, string name, string ext)
    {
        var p = Path.Combine(dir, name + ext);
        for (int i = 1; File.Exists(p); i++) p = Path.Combine(dir, $"{name}_{i}{ext}");
        return p;
    }
}
