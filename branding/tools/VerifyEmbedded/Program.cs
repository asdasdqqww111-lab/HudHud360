// Check each packaged branding resource against the generated file without
// starting WPF or extracting anything to a shared temporary directory.
// Usage: dotnet run --project branding/tools/VerifyEmbedded -- <dll> <assets>
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Resources;

var asm = Assembly.LoadFrom(args[0]);
var assets = args.Length > 1 ? args[1] : "src/HudHud360.App/Assets";
using var res = asm.GetManifestResourceStream("HudHud360.g.resources")
    ?? throw new InvalidDataException("Missing HudHud360.g.resources");
using var rs = new ResourceReader(res);
var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
foreach (var file in Directory.GetFiles(assets)) expected.Add("assets/" + Path.GetFileName(file), file);
foreach (System.Collections.DictionaryEntry entry in rs)
{
    var key = (string)entry.Key;
    if (!key.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) continue;
    if (!expected.Remove(key, out var file)) throw new InvalidDataException("Unexpected asset: " + key);
    using var bytes = new MemoryStream();
    ((Stream)entry.Value).CopyTo(bytes);
    if (!bytes.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(file)))
        throw new InvalidDataException("Mismatch: " + key);
    Console.WriteLine("  PASS  embedded " + key);
}
if (expected.Count > 0) throw new InvalidDataException("Missing: " + string.Join(", ", expected.Keys));
