using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WutheringWavesSteamBridge
{
    internal static class CoreTests
    {
        private static int count;
        private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); count++; Console.WriteLine("PASS " + message); }
        private static void Throws(Action action, string message)
        { bool threw = false; try { action(); } catch (IOException) { threw = true; } catch (InvalidOperationException) { threw = true; } Check(threw, message); }
        private static void ThrowsData(Action action, string message)
        { bool threw = false; try { action(); } catch (InvalidDataException) { threw = true; } Check(threw, message); }
        private static int Main(string[] args)
        {
            string root = Path.Combine(Path.GetTempPath(), "WutheringWavesBridge-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                QualityTests();
                ShardTests(root);
                Check(BridgeRuntime.AcceptSteamLaunch("3513350", null, false), "accept normal Steam app identity");
                Check(BridgeRuntime.AcceptSteamLaunch(null, "3513350", false), "accept SteamGameId when SteamAppId is missing");
                Check(BridgeRuntime.AcceptSteamLaunch("0", "3513350", false), "accept SteamGameId when SteamAppId is zero");
                Check(BridgeRuntime.AcceptSteamLaunch(null, null, true), "accept managed installation without environment or Steam process access");
                Check(BridgeRuntime.AcceptSteamLaunch("0", "0", true), "accept managed installation with zero identities");
                Check(BridgeRuntime.AcceptSteamLaunch("480", null, true), "accept managed installation with inherited app identity");
                Check(BridgeRuntime.AcceptSteamLaunch("480", "123", true), "accept managed installation with both identities stale");
                Check(BridgeRuntime.AcceptSteamLaunch("3513350", "480", false), "accept expected app identity despite conflicting game identity");
                Check(BridgeRuntime.AcceptSteamLaunch("480", "3513350", false), "accept expected game identity despite conflicting app identity");
                Check(BridgeRuntime.AcceptSteamLaunch(" 3513350 ", null, false), "trim Steam identity whitespace");
                Check(!BridgeRuntime.AcceptSteamLaunch(null, null, false), "reject unmanaged launch without any Steam identity");
                Check(!BridgeRuntime.AcceptSteamLaunch("480", "123", false), "reject unmanaged launch with unrelated identities");
                var vdf = KeyValues.Parse("//comment\n\"root\" { \"path\" \"D:\\\\游戏\\\\Wuthering Waves\" \"a\" { \"b\" \"quoted\\\"text\" } }");
                var roundtrip = KeyValues.Parse(KeyValues.Render(vdf));
                Check(KeyValues.String(KeyValues.Child(roundtrip, "root"), "path") == @"D:\游戏\Wuthering Waves", "VDF Unicode path roundtrip");
                Check(KeyValues.String(KeyValues.Child(KeyValues.Child(roundtrip, "root"), "a"), "b") == "quoted\"text", "VDF escaped quotes");
                Check(Arguments.Quote(@"C:\a b\") == "\"C:\\a b\\\\\"", "Windows trailing slash quoting");
                string exe = Path.Combine(root, "source.exe"); File.WriteAllBytes(exe, new byte[] { 77, 90, 1, 2 });
                var metadata = new Metadata { Executable = "Client.exe", Build = "123", Depots = new Dictionary<string, string> { { "3513351", "987" } } };
                for (int mode = 0; mode < 5; mode++)
                {
                    string steam = Path.Combine(root, "Steam " + mode), home = Path.Combine(root, "data " + mode);
                    string manifest = Path.Combine(steam, "steamapps", "appmanifest_3513350.acf"); Directory.CreateDirectory(Path.GetDirectoryName(manifest));
                    byte[] original = Encoding.UTF8.GetBytes("\ufeff\"AppState\"\r\n{\r\n\t\"installdir\" \"Original international\"\r\n}\r\n");
                    string international = Path.Combine(steam, "steamapps", "common", "Original international", "Client.exe");
                    if (mode == 1 || mode == 2 || mode == 4) { File.WriteAllBytes(manifest, original); Directory.CreateDirectory(Path.GetDirectoryName(international)); File.WriteAllText(international, "original game"); }
                    var service = new InstallFiles(home); var state = service.Prepare(steam, manifest, exe, metadata, 76561197960265728UL, mode == 4);
                    Check(File.Exists(service.StatePath), "transaction state saved before mutation mode=" + mode);
                    if (mode == 2)
                    {
                        service.Commit(state); service.Rollback(state);
                        Check(File.ReadAllBytes(manifest).SequenceEqual(original), "rollback restores exact original bytes"); continue;
                    }
                    if (mode != 3) service.Commit(state);
                    if (mode == 1)
                    {
                        Throws(() => service.Prepare(steam, manifest, exe, metadata, 1, false), "repeat enable cannot overwrite original backup");
                        File.WriteAllText(Path.Combine(state.BridgeDirectory, "user-note.txt"), "keep");
                    }
                    service.Restore(state); service.FinishRestore();
                    Check(!File.Exists(service.StatePath), "restore clears state mode=" + mode);
                    Check(state.WasInstalled ? File.ReadAllBytes(manifest).SequenceEqual(original) : !File.Exists(manifest), "restore previous Steam install state mode=" + mode);
                    if (mode == 1 || mode == 4) Check(File.ReadAllText(international) == "original game", "international game files preserved mode=" + mode);
                    if (mode == 1) Check(File.ReadAllText(Path.Combine(state.BridgeDirectory, "user-note.txt")) == "keep", "uninstall preserves unrelated files");
                }
                {
                    string steam = Path.Combine(root, "copy-failure"), home = Path.Combine(root, "copy-failure-data");
                    string manifest = Path.Combine(steam, "steamapps", "appmanifest_3513350.acf");
                    Directory.CreateDirectory(Path.GetDirectoryName(manifest)); File.WriteAllText(manifest, "original manifest");
                    var service = new InstallFiles(home);
                    Throws(() => service.Prepare(steam, manifest, exe + ".missing", metadata, 1, false), "failed bridge copy rolls back");
                    Check(File.ReadAllText(manifest) == "original manifest" && !File.Exists(service.StatePath), "failed install leaves original manifest and no active state");
                }
                {
                    string steam = Path.Combine(root, "validation"), home = Path.Combine(root, "validation-data");
                    string manifest = Path.Combine(steam, "steamapps", "appmanifest_3513350.acf");
                    var service = new InstallFiles(home); var state = service.Prepare(steam, manifest, exe, metadata, 1, false); service.Commit(state);
                    File.WriteAllText(manifest, "\"AppState\" { \"installdir\" \"External game\" }");
                    Throws(() => service.Restore(state), "external manifest changes are preserved for review");
                    File.Copy(state.ManagedManifestBackup, manifest, true); service.Restore(state); service.FinishRestore();
                }
                {
                    string steam = Path.Combine(root, "pin"), home = Path.Combine(root, "pin-data");
                    string manifest = Path.Combine(steam, "steamapps", "appmanifest_3513350.acf");
                    Directory.CreateDirectory(Path.GetDirectoryName(manifest));
                    var service = new InstallFiles(home); var state = service.Prepare(steam, manifest, exe, metadata, 1, false); service.Commit(state);
                    Check(File.ReadAllText(manifest).Contains(App.BuildPin), "manifest pins build id above any real build");
                    File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(App.BuildPin, "42"));
                    service.Reassert(state);
                    Check(File.ReadAllText(manifest).Contains(App.BuildPin), "reassert restores pinned build id");
                    service.Restore(state); service.FinishRestore();
                }
                Console.WriteLine("ALL " + count + " CHECKS PASSED"); return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
            finally
            {
                string full = Path.GetFullPath(root);
                if (full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(full).StartsWith("WutheringWavesBridge-tests-")) Directory.Delete(full, true);
            }
        }
        private static void WriteKey(BinaryWriter w, Dictionary<string, uint> keys, byte type, string key)
        { w.Write(type); w.Write(keys[key]); }
        private static void WriteStringValue(BinaryWriter w, Dictionary<string, uint> keys, string key, string value)
        { WriteKey(w, keys, 1, key); w.Write(Encoding.UTF8.GetBytes(value)); w.Write((byte)0); }
        private static void ShardTests(string root)
        {
            Check(KeyValues.ShardIndex(3513350) == 0x96, "v42 shard index matches MurmurHash3 finalizer");
            string steam = Path.Combine(root, "shard-steam"), directory = Path.Combine(steam, "appcache", "appinfo");
            Directory.CreateDirectory(directory);
            var keyList = new List<string> { "appinfo", "config", "launch", "0", "executable", "depots", "branches", "public", "buildid", "3513351", "manifests", "gid" };
            var keys = new Dictionary<string, uint>(); var table = new MemoryStream();
            for (int i = 0; i < keyList.Count; i++)
            {
                keys[keyList[i]] = (uint)i;
                byte[] bytes = Encoding.UTF8.GetBytes(keyList[i]); table.Write(bytes, 0, bytes.Length); table.WriteByte(0);
            }
            byte[] vdf;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                WriteKey(w, keys, 0, "appinfo");
                WriteKey(w, keys, 0, "config"); WriteKey(w, keys, 0, "launch"); WriteKey(w, keys, 0, "0");
                WriteStringValue(w, keys, "executable", "Client.exe");
                w.Write((byte)8); w.Write((byte)8); w.Write((byte)8);
                WriteKey(w, keys, 0, "depots");
                WriteKey(w, keys, 0, "branches"); WriteKey(w, keys, 0, "public");
                WriteStringValue(w, keys, "buildid", "123");
                w.Write((byte)8); w.Write((byte)8);
                WriteKey(w, keys, 0, "3513351"); WriteKey(w, keys, 0, "manifests"); WriteKey(w, keys, 0, "public");
                WriteStringValue(w, keys, "gid", "987");
                w.Write((byte)8); w.Write((byte)8); w.Write((byte)8);
                w.Write((byte)8); w.Write((byte)8); w.Write((byte)8);
                w.Flush(); vdf = ms.ToArray();
            }
            byte[] hash; using (var sha = SHA1.Create()) hash = sha.ComputeHash(vdf);
            byte[] data = new byte[20 + vdf.Length]; Buffer.BlockCopy(hash, 0, data, 0, 20); Buffer.BlockCopy(vdf, 0, data, 20, vdf.Length);
            string file = Path.Combine(directory, "appinfo_" + KeyValues.ShardIndex(3513350).ToString("x2") + ".vdf");
            using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write))
            using (var w = new BinaryWriter(fs))
            {
                w.Write(0x0756442Au); w.Write(1u); w.Write((uint)KeyValues.ShardIndex(3513350)); w.Write(256u);
                w.Write(1u); w.Write(80u); w.Write((uint)keyList.Count); w.Write((uint)table.Length); w.Write((uint)data.Length);
                w.Write(0u); w.Write(0u);
                w.Write(3513350u); w.Write(0u); w.Write((uint)data.Length); w.Write(64u); w.Write(new byte[64]);
                w.Write(table.ToArray()); w.Write(data);
            }
            var metadata = KeyValues.ReadAppInfo(steam, 3513350);
            Check(metadata.Build == "123", "v42 shard reads build id");
            Check(metadata.Executable == "Client.exe", "v42 shard reads executable");
            Check(metadata.Depots.ContainsKey("3513351") && metadata.Depots["3513351"] == "987", "v42 shard reads depot manifest");
            Check(KeyValues.ReadAppInfo(file).Build == "123", "v42 shard path overload reads metadata");
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite))
            {
                fs.Position = fs.Length - 1; int last = fs.ReadByte(); fs.Position = fs.Length - 1; fs.WriteByte((byte)(last ^ 0xFF));
            }
            ThrowsData(() => KeyValues.ReadAppInfo(steam, 3513350), "v42 shard rejects mismatched binary SHA-1");
        }
        private static void QualityTests()
        {
            Check(QualityPackage.Get(null) == QualityPackage.Hd, "null quality defaults to HD");
            Check(QualityPackage.Get("") == QualityPackage.Hd, "empty quality defaults to HD");
            Check(QualityPackage.Get("hd") == QualityPackage.Hd, "hd quality resolves to HD");
            Check(QualityPackage.Get("sd") == QualityPackage.Sd, "sd quality resolves to SD");
            Check(QualityPackage.Get("uhd") == QualityPackage.Uhd, "uhd quality resolves to UHD");
            Check(QualityPackage.Get("HD").Id == "hd", "quality id is lowercase");
            Throws(() => QualityPackage.Get("4k"), "unknown quality throws");
            Check(QualityPackage.All.Length == 3, "three quality packages defined");
        }
    }
}
