using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using HudHud360.Engines.Templates;

namespace HudHud360.TemplatePackageBuilder;

/// <summary>
/// Builds the official «مخزن جديد» template package (.hh360) through the platform's own
/// <see cref="NewWarehousePackageBuilder"/> and validates the produced ZIP (entries, manifest
/// format, IncludesData=false, derived-stock design). Run on a machine/CI with the .NET SDK:
/// <c>dotnet run --project tools/TemplatePackageBuilder/HudHud360.TemplatePackageBuilder.csproj -c Release -- artifacts/HudHud360-NewWarehouse-1.0.0.hh360</c>
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        var destination = args.Length > 0
            ? args[0]
            : Path.Combine("artifacts", NewWarehousePackageBuilder.FileName);
        try
        {
            var (path, sha) = NewWarehousePackageBuilder.Build(destination);
            Console.WriteLine($"package: {Path.GetFullPath(path)}");
            Console.WriteLine($"sha256: {sha}");
            Console.WriteLine($"bytes: {new FileInfo(path).Length}");

            using var zip = ZipFile.OpenRead(path);
            var entries = zip.Entries.Select(e => e.FullName).ToList();
            Console.WriteLine("entries: " + string.Join(", ", entries));
            var manifest = ReadEntry(zip, "package.json") ?? Fail("missing package.json entry");
            var design = ReadEntry(zip, "design.json") ?? Fail("missing design.json entry");
            Require(manifest.Contains("HudHud360.Package"), "manifest format HudHud360.Package");
            var manifestCompact = manifest.Replace(" ", "");
            var designCompact = design.Replace(" ", "");
            Require(manifestCompact.Contains("\"includesData\":false"), "manifest IncludesData=false");
            Require(manifestCompact.Contains("\"templateId\":\"NewWarehouse\""), "manifest template id NewWarehouse");
            Require(designCompact.Contains("\"derivedStock\""), "design contains derivedStock def");
            Require(designCompact.Contains("\"enabled\":true"), "design derivedStock enabled");
            Require(design.Contains("StockMovements"), "design contains StockMovements table");
            Require(entries.Count == 2, "exactly two entries (package.json + design.json)");
            Console.WriteLine("VALIDATION OK");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAILED: " + ex.Message);
            return 1;
        }
    }

    private static string? ReadEntry(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null) return null;
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static void Require(bool condition, string what)
    {
        if (!condition) Fail("validation failed - " + what);
    }

    private static string Fail(string message) => throw new InvalidOperationException(message);
}
