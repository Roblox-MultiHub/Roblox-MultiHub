using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace RobloxMultiHub
{
    // "Update shield": MultiHub keeps its own copy of every Roblox version its accounts need, side by side.
    // Roblox can give different accounts different versions (release channels); the official installer then
    // reinstalls back and forth and closes every client each time. Own folders + direct launch avoids that.
    public static class RobloxVersions
    {
        const string Cdn = "https://setup.rbxcdn.com/channel/common/";
        const string Settings = "https://clientsettings.roblox.com/v2/";
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        static readonly Dictionary<string, string> Folders = new Dictionary<string, string>
        {
            {"RobloxApp.zip",""},{"Libraries.zip",""},{"redist.zip",""},{"WebView2.zip",""},
            {"shaders.zip","shaders"},{"ssl.zip","ssl"},
            {"content-avatar.zip",@"content\avatar"},{"content-configs.zip",@"content\configs"},
            {"content-fonts.zip",@"content\fonts"},{"content-sky.zip",@"content\sky"},
            {"content-sounds.zip",@"content\sounds"},{"content-textures2.zip",@"content\textures"},
            {"content-models.zip",@"content\models"},{"content-textures3.zip",@"PlatformContent\pc\textures"},
            {"content-terrain.zip",@"PlatformContent\pc\terrain"},{"content-platform-fonts.zip",@"PlatformContent\pc\fonts"},
            {"content-platform-dictionaries.zip",@"PlatformContent\pc\shared_compression_dictionaries"},
            {"extracontent-luapackages.zip",@"ExtraContent\LuaPackages"},{"extracontent-translations.zip",@"ExtraContent\translations"},
            {"extracontent-models.zip",@"ExtraContent\models"},{"extracontent-textures.zip",@"ExtraContent\textures"},
            {"extracontent-places.zip",@"ExtraContent\places"}
        };

        static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        static string Root { get { return Path.Combine(Store.Dir, "Versions"); } }

        static async Task<object> GetJson(string url, string cookie)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (cookie != null) req.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
                using (HttpResponseMessage r = await Http.SendAsync(req))
                {
                    r.EnsureSuccessStatusCode();
                    return Json.Parse(await r.Content.ReadAsStringAsync());
                }
            }
        }

        // Returns RobloxPlayerBeta.exe of the version this account needs, or null (caller falls back).
        public static async Task<string> Prepare(Account a, Action<string> log)
        {
            try
            {
                string channel = "";
                try { channel = Json.Str(await GetJson(Settings + "user-channel?binaryType=WindowsPlayer", a.Cookie), "channelName"); }
                catch (Exception ex) { Log.Write("Channel lookup failed, using production: " + ex.Message); }
                bool production = channel.Length == 0 || channel.Equals("production", StringComparison.OrdinalIgnoreCase)
                    || channel.Equals("live", StringComparison.OrdinalIgnoreCase);
                string guid = "";
                if (!production)
                {
                    try { guid = Json.Str(await GetJson(Settings + "client-version/WindowsPlayer/channel/" + Uri.EscapeDataString(channel), a.Cookie), "clientVersionUpload"); }
                    catch (Exception) { production = true; }
                }
                if (guid.Length == 0) { production = true; guid = Json.Str(await GetJson(Settings + "client-version/WindowsPlayer", null), "clientVersionUpload"); }
                if (!guid.StartsWith("version-") || guid.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException("unexpected version id");

                string dir = Path.Combine(Root, guid);
                string done = Path.Combine(dir, ".complete");
                await Gate.WaitAsync();          // the watcher and a batch launch may ask for the same version
                try
                {
                    if (!File.Exists(done))
                    {
                        log("Update shield: preparing Roblox " + guid + " (once per version; open windows stay open)...");
                        await Task.Run(() => Install(guid, dir, log));
                        File.WriteAllText(done, "");
                        Cleanup(guid);
                    }
                }
                finally { Gate.Release(); }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\ROBLOX Corporation\Environments\RobloxPlayer\Channel"))
                    k.SetValue("www.roblox.com", production ? "" : channel);
                return Path.Combine(dir, "RobloxPlayerBeta.exe");
            }
            catch (Exception ex)
            {
                Log.Error("UpdateShield", ex);
                log("Update shield could not prepare Roblox (" + ex.GetBaseException().Message + ") - using the normal installation.");
                return null;
            }
        }

        static void Install(string guid, string dir, Action<string> log)
        {
            string tmp = dir + ".tmp";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(tmp);
            // Note: log() touches the UI, so nothing is logged from this background thread.
            string[] lines = Http.GetStringAsync(Cdn + guid + "-rbxPkgManifest.txt").Result.Replace("\r", "").Split('\n');
            if (lines[0] != "v0") throw new InvalidDataException("unknown package list format");
            for (int i = 1; i + 3 < lines.Length; i += 4)
            {
                string name = lines[i], md5 = lines[i + 1], sub;
                if (!name.EndsWith(".zip") || name == "WebView2RuntimeInstaller.zip") continue;
                if (!Folders.TryGetValue(name, out sub)) { Log.Write("Update shield: unknown package " + name); continue; }
                byte[] data = Http.GetByteArrayAsync(Cdn + guid + "-" + name).Result;
                using (MD5 h = MD5.Create())
                    if (!BitConverter.ToString(h.ComputeHash(data)).Replace("-", "").Equals(md5, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("damaged download: " + name);
                Extract(data, Path.Combine(tmp, sub));
            }
            if (!File.Exists(Path.Combine(tmp, "RobloxPlayerBeta.exe"))) throw new FileNotFoundException("RobloxPlayerBeta.exe is missing");
            File.WriteAllText(Path.Combine(tmp, "AppSettings.xml"),
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<Settings>\r\n\t<ContentFolder>content</ContentFolder>\r\n\t<BaseUrl>http://www.roblox.com</BaseUrl>\r\n</Settings>\r\n");
            Directory.Move(tmp, dir);
        }

        static void Extract(byte[] zip, string target)
        {
            string root = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(root);
            using (ZipArchive z = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    string rel = e.FullName.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                    string path = Path.GetFullPath(Path.Combine(root, rel));
                    if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;   // never write outside the folder
                    if (rel.Length == 0 || rel[rel.Length - 1] == Path.DirectorySeparatorChar) { Directory.CreateDirectory(path); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (Stream from = e.Open())
                    using (FileStream to = File.Create(path)) from.CopyTo(to);
                }
        }

        // Keeps the three newest versions; never deletes while a Roblox client is open.
        static void Cleanup(string keep)
        {
            if (Launcher.RobloxPids().Count > 0) return;
            foreach (DirectoryInfo d in new DirectoryInfo(Root).GetDirectories().Where(x => x.Name != keep)
                         .OrderByDescending(x => x.CreationTimeUtc).Skip(2))
                try { d.Delete(true); } catch (Exception) { }
        }

        // While clients are open, stop Roblox's installer before it closes them.
        static Timer guard;
        static int busy;
        public static volatile bool Launching;
        public static void StartGuard()
        {
            if (guard != null) return;
            guard = new Timer(delegate
            {
                if (!Store.Settings.UpdateShield || Interlocked.Exchange(ref busy, 1) == 1) return;
                try
                {
                    if (Launching || Launcher.RobloxPids().Count > 0)
                        foreach (string n in new[] { "RobloxPlayerInstaller", "RobloxPlayerLauncher" })
                            foreach (Process p in Process.GetProcessesByName(n))
                                using (p)
                                    try { p.Kill(); Log.Write("Update shield: stopped Roblox's installer. If an account did not start, launch it again."); }
                                    catch (Exception) { }
                }
                catch (Exception) { }
                finally { Interlocked.Exchange(ref busy, 0); }
            }, null, 0, 250);
        }
    }
}
