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
    readonly Dictionary<string, string> ok = new(); // ager check-e thik chhilo, abar porhar dorkar nai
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
            Text = "JPEG fix for Photoshop",
            Visible = true,
            ContextMenuStrip = menu
        };

        icon.ShowBalloonTip(4000, "WhatsApp to Photoshop",
            firstRun
                ? "Ei folder o sub folder-er JPEG Photoshop-e khulbe emon kore thik hobe. PC chalu holei eta auto cholbe."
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
            foreach (var f in Directory.EnumerateFiles(watch, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System }))
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is not (".jpg" or ".jpeg")) continue;

                var fi = new FileInfo(f);
                var sig = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                if (failed.TryGetValue(f, out var s) && s == sig) continue;
                if (ok.TryGetValue(f, out var o) && o == sig) continue;

                // Download ekhono cholche hote pare - kichu khon opekkha
                if (DateTime.UtcNow - fi.LastWriteTimeUtc < TimeSpan.FromSeconds(1.5)) continue;

                try
                {
                    // Photoshop error fix: DQT/DHT/SOFn marker nai emon JPEG
                    if (JpegNeedsFix(f)) Repair(f);
                    else ok[f] = sig;
                }
                catch (IOException) { /* file ekhono use hocche, porer tick-e abar try */ }
                catch (UnauthorizedAccessException) { }
                catch { failed[f] = sig; }
            }
        }
        catch { }
        finally { Interlocked.Exchange(ref busy, 0); }
    }

    // JPEG-er header-e SOFn + DQT + DHT SOS-er age ache kina dekhe.
    // Na thakle (ba file JPEG-i na hole) true dey, mane repair dorkar.
    static bool JpegNeedsFix(string f)
    {
        using var fs = File.Open(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var b = new byte[(int)Math.Min(fs.Length, 1 << 20)];
        int n = fs.Read(b, 0, b.Length);
        if (n < 4) return false;
        if (b[0] != 0xFF || b[1] != 0xD8) return true; // JPEG-i na (jemon WebP .jpeg nam-e)

        bool sof = false, dqt = false, dht = false;
        int i = 2;
        while (i + 3 < n)
        {
            if (b[i] != 0xFF) { i++; continue; }
            int m = b[i + 1];
            if (m == 0xFF) { i++; continue; }
            if (m == 0x00 || m == 0x01 || (m >= 0xD0 && m <= 0xD7)) { i += 2; continue; }
            if (m == 0xD9) break;
            if (m == 0xDA) return !(sof && dqt && dht);
            int len = (b[i + 2] << 8) | b[i + 3];
            if (m == 0xDB) dqt = true;
            else if (m == 0xC4) dht = true;
            else if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC) sof = true;
            i += 2 + len;
        }
        return false; // header-e SOS paoa gelo na (truncated), amra ar ghatbo na
    }

    // Bhanga JPEG ke standard JPEG hishebe abar likhe (same nam, same date).
    void Repair(string file)
    {
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }

        var created = File.GetCreationTime(file);
        var modified = File.GetLastWriteTime(file);
        string tmp = file + ".tmp";
        bool png;
        try
        {
            using (var img = new MagickImage(file))
            {
                img.AutoOrient();
                png = img.HasAlpha;
                if (!png) img.Quality = 95;
                img.Write(tmp, png ? MagickFormat.Png : MagickFormat.Jpeg);
            }

            if (!File.Exists(tmp) || new FileInfo(tmp).Length == 0) throw new Exception("repair failed");
            if (!png && JpegNeedsFix(tmp)) throw new Exception("still broken");

            string dest = file;
            if (png)
            {
                dest = Unique(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file), ".png");
                File.Move(tmp, dest);
                File.Delete(file);
            }
            else
            {
                File.Move(tmp, file, true); // original replace
            }
            tmp = "";

            try
            {
                File.SetCreationTime(dest, created);
                File.SetLastWriteTime(dest, modified);
            }
            catch { }
        }
        finally
        {
            if (tmp != "" && File.Exists(tmp))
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
