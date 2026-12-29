using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

static class Build
{
    static void Install(string root, string id, string expected, params string[] files)
    {
        var url = "https://thunderstore.io/package/download/" + id + "/";
        byte[] bytes;
        using (var client = new WebClient())
            bytes = client.DownloadData(url);
        using (var sha = SHA256.Create())
            if (BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "") != expected)
                throw new InvalidDataException("Checksum mismatch for " + id);

        var folder = Directory.CreateDirectory(Path.Combine(root, "plugins", id.Split('/')[1]));
        using (var zip = new ZipArchive(new MemoryStream(bytes)))
            foreach (var file in files)
                zip.GetEntry(file).ExtractToFile(Path.Combine(folder.FullName, Path.GetFileName(file)));
    }

    static void Main()
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        var root = ".stage-" + Guid.NewGuid();
        Directory.CreateDirectory(root);
        try
        {
            Install(root, "shudnal/ExtraSlots/1.2.25",
                "EFBCAC3707ACB8AB9F5667B4FF5E80C2B43A065346DC232DC4602B7B7827AEDB",
                "ExtraSlots.dll");
            Install(root, "ValheimModding/YamlDotNet/16.3.1",
                "2280480D2ADD7D6A7A17B882F9B755145160C852E89A14794D1493D08495D2AC",
                "plugins/YamlDotNet.dll", "plugins/YamlDotNetDetector.dll", "LICENSE.txt");
            Install(root, "shudnal/ConditionalConfigSync/1.0.5",
                "EF0FB4F2D37E36224BE619AFC9F311863E364111112F64D75A776F66656A3B5E",
                "ConditionalConfigSync.dll", "ConditionalConfigSync.Plugin.dll");
            const string config = "shudnal.ExtraSlots.cfg";
            Directory.CreateDirectory(Path.Combine(root, "config"));
            File.Copy(config, Path.Combine(root, "config", config));
            Directory.CreateDirectory("dist");
            Directory.Move(root, Path.Combine("dist", "BepInEx"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
