using System.Security.Cryptography;
using System.Text.Json;
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This publisher uses Windows DPAPI.");
if (args.Length is not (2 or 4))
    throw new ArgumentException("Use init KEY_PATH or sign KEY_PATH VERSION BUILD_DIRECTORY.");
using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var keyFile = Path.GetFullPath(args[1]);
if (args[0] == "init")
{
    var raw = signer.ExportPkcs8PrivateKey();
    try
    {
        using var file = new FileStream(keyFile,FileMode.CreateNew,FileAccess.Write);
        file.Write(ProtectedData.Protect(raw,null,DataProtectionScope.CurrentUser));
    }
    finally { CryptographicOperations.ZeroMemory(raw); }
}
else if (args[0] == "sign" && args.Length==4)
{
    var raw = ProtectedData.Unprotect(File.ReadAllBytes(keyFile),null,DataProtectionScope.CurrentUser);
    try { signer.ImportPkcs8PrivateKey(raw,out _); }
    finally { CryptographicOperations.ZeroMemory(raw); }
    var folder = args[3];
    var hashes = new Dictionary<string,string>();
    foreach (var file in new[]{"GlideDesk-win-x64.zip","GlideDesk-linux-x64.tar.gz","GlideDesk-osx-arm64.zip","GlideDesk-osx-x64.zip"})
    {
        using var src = File.OpenRead(Path.Combine(folder,file));
        hashes.Add(file,Convert.ToHexString(SHA256.HashData(src)));
    }
    var payload=JsonSerializer.SerializeToUtf8Bytes(new { Version=Version.Parse(args[2]).ToString(3), Hashes=hashes });
    var signature=signer.SignData(payload,HashAlgorithmName.SHA256);
    File.WriteAllBytes(Path.Combine(folder,"update.json"),JsonSerializer.SerializeToUtf8Bytes(new {Payload=payload,Signature=signature}));
}
else throw new ArgumentException("Unknown command.");
Console.WriteLine(Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()));
