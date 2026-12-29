using GlideDesk;
using System.Text.Json;

static class UpdateChecks
{
    public static async Task Run(string source)
    {
        bool online = source == "github";
        var info = online ? await Updates.Check() : Updates.Parse(File.ReadAllBytes(Path.Combine(source, "update.json")));
        Console.WriteLine($"Signed manifest for {info.Version}, target {info.FileName}");

        var bytes = online ? await Updates.Fetch(info) : File.ReadAllBytes(Path.Combine(source, info.FileName));
        Updates.Verify(bytes, info);
        var sandbox = Directory.CreateTempSubdirectory("glidedesk-verify-");
        var path = Updates.Extract(bytes, sandbox.FullName);
        if (!File.Exists(path) && !Directory.Exists(path)) throw new IOException("Did not extract.");
        Console.WriteLine("Verified release download and extraction");
        bytes[^1] ^= 1;
        try { Updates.Verify(bytes, info); throw new Exception("Bad digest accepted."); }
        catch (InvalidDataException) { Console.WriteLine("Rejected modified package"); }
        if (!online)
        {
            var obj = JsonSerializer.Deserialize<Dictionary<string, byte[]>>(File.ReadAllBytes(Path.Combine(source, "update.json")))!;
            obj["Signature"][0] ^= 1;
            try { Updates.Parse(JsonSerializer.SerializeToUtf8Bytes(obj)); throw new Exception("Bad manifest accepted."); }
            catch (InvalidDataException) { Console.WriteLine("Rejected modified release signature"); }
        }
        if (File.Exists(path)) { File.Delete(path); sandbox.Delete(); }
    }
}
