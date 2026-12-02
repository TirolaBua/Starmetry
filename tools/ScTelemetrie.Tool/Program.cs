using System.Globalization;
using Google.Protobuf.Reflection;
using ScTelemetrie.Core.Channels;
using ScTelemetrie.Core.Protocol;
using ScTelemetrie.Core.Schema;

// sct – command-line helper for Starmetry
//   sct channels [scRoot]                    channels, builds, USER.cfg
//   sct extract  <StarCitizen.exe> <out.desc> extract the schema (FileDescriptorSet)
//   sct fields   <schema.desc>                list field paths
//   sct probe    <schema.desc> [port] [n]     read n frames from the game and print them
//   sct actions  <schema.desc> [port]         ListTriggerableActions
//   sct trigger  <schema.desc> <action> [port] [hold_ms]
//   sct keygen   <folder>                     signing key: release-key.pem (private) + release-key.pub.pem
//   sct sign     <file> <release-key.pem>     write <file>.sig (ECDSA P-256, update packages)
//   sct verify   <file> <public.pem>          verify the signature <file>.sig

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
var a = args;
if (a.Length == 0) return Usage();

try
{
    switch (a[0])
    {
        // Signatures of the update packages
        case "keygen" when a.Length >= 2:
        {
            var priv = Path.Combine(a[1], "release-key.pem");
            var pub = Path.Combine(a[1], "release-key.pub.pem");
            if (File.Exists(priv)) { Console.Error.WriteLine($"{priv} exists – not overwritten."); return 1; }
            var (privatePem, publicPem) = ScTelemetrie.Core.Update.ReleaseSigning.CreateKeyPair();
            Directory.CreateDirectory(a[1]);
            File.WriteAllText(priv, privatePem + "\n");
            File.WriteAllText(pub, publicPem + "\n");
            Console.WriteLine($"private: {priv}\npublic:  {pub}");
            Console.WriteLine(publicPem);
            return 0;
        }
        case "sign" when a.Length >= 3:
        {
            var sig = ScTelemetrie.Core.Update.ReleaseSigning.Sign(File.ReadAllBytes(a[1]), File.ReadAllText(a[2]));
            File.WriteAllText(a[1] + ".sig", sig + "\n");
            Console.WriteLine($"{a[1]}.sig");
            return 0;
        }
        case "verify" when a.Length >= 3:
        {
            var ok = ScTelemetrie.Core.Update.ReleaseSigning.Verify(File.ReadAllBytes(a[1]), File.ReadAllText(a[1] + ".sig"), File.ReadAllText(a[2]));
            Console.WriteLine(ok ? "signature OK" : "signature INVALID");
            return ok ? 0 : 1;
        }
        case "channels":
        {
            var root = a.Length > 1 ? a[1] : ScTelemetrie.Core.Settings.AppSettings.DefaultScRoot;
            foreach (var c in ChannelScanner.Scan(root))
            {
                var cfg = c.LoadUserCfg();
                Console.WriteLine($"{c.Name,-8} {c.Manifest?.Display ?? "(no manifest)",-32} exe {c.ExeLastWriteUtc:yyyy-MM-dd HH:mm}Z  key {c.BuildKey}");
                Console.WriteLine($"         USER.cfg: {(cfg.Exists ? $"yes, telemetry={(cfg.TelemetryOn ? "on" : "off")}, actions={cfg.Get(UserCfg.TriggerActionsEnabled) ?? "-"}, port={cfg.Port?.ToString() ?? "-"}" : "no")}");
            }
            return 0;
        }
        case "extract" when a.Length >= 3:
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var set = SchemaExtractor.ExtractFromFile(a[1]);
            var schema = TelemetrySchema.Load(set);
            File.WriteAllBytes(a[2], schema.ToBytes());
            Console.WriteLine($"{set.File.Count} file(s) in {sw.ElapsedMilliseconds} ms: {string.Join(", ", set.File.Select(f => $"{f.Name} ({f.MessageType.Count} msg, {f.Service.Count} svc)"))}");
            Console.WriteLine($"RPCs: {string.Join(", ", schema.Service?.Methods.Select(m => m.Name) ?? [])}");
            return 0;
        }
        case "fields" when a.Length >= 2:
        {
            var schema = Load(a[1]);
            foreach (var f in schema.Fields)
                Console.WriteLine($"{new string(' ', f.Depth * 2)}{f.Path.Split('.')[^1]}{(f.IsRepeated ? "[]" : "")} : {f.TypeName}   ({f.Path})");
            return 0;
        }
        case "probe" when a.Length >= 2:
        {
            var schema = Load(a[1]);
            var port = a.Length > 2 ? int.Parse(a[2]) : 2942;
            var n = a.Length > 3 ? int.Parse(a[3]) : 3;
            using var client = new TelemetryClient("127.0.0.1", port, schema);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var i = 0;
            await foreach (var frame in client.StreamAsync(cts.Token))
            {
                Console.WriteLine($"--- Frame {++i}");
                foreach (var (k, v) in frame.Values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    Console.WriteLine($"{k} = {v}");
                foreach (var (k, v) in frame.Unknown)
                    Console.WriteLine($"{k} = (unknown) {v}");
                if (i >= n) break;
            }
            if (i == 0) Console.WriteLine("No frames (has the character spawned?).");
            return 0;
        }
        case "actions" when a.Length >= 2:
        {
            var schema = Load(a[1]);
            using var client = new TelemetryClient("127.0.0.1", a.Length > 2 ? int.Parse(a[2]) : 2942, schema);
            var list = await client.ListActionsAsync();
            foreach (var g in list.GroupBy(x => x.Category).OrderBy(g => g.Key))
                Console.WriteLine($"{g.Key}: {string.Join(", ", g.Select(x => x.Name + (x.Holdable ? "*" : "")))}");
            Console.WriteLine($"{list.Count} actions (* = holdable)");
            return 0;
        }
        case "trigger" when a.Length >= 3:
        {
            var schema = Load(a[1]);
            using var client = new TelemetryClient("127.0.0.1", a.Length > 3 ? int.Parse(a[3]) : 2942, schema);
            uint? hold = a.Length > 4 ? uint.Parse(a[4]) : null;
            var r = await client.TriggerAsync(a[2], hold);
            Console.WriteLine($"{r.Status} {r.Message}");
            return r.Ok ? 0 : 1;
        }
        default:
            return Usage();
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.GetType().Name}: {ex.Message}");
    return 2;
}

static TelemetrySchema Load(string path) =>
    TelemetrySchema.Load(FileDescriptorSet.Parser.ParseFrom(File.ReadAllBytes(path)));

static int Usage()
{
    Console.WriteLine("""
        sct channels [scRoot]
        sct extract  <StarCitizen.exe> <out.desc>
        sct fields   <schema.desc>
        sct probe    <schema.desc> [port=2942] [frames=3]
        sct actions  <schema.desc> [port=2942]
        sct trigger  <schema.desc> <action> [port=2942] [hold_ms]
        """);
    return 1;
}
