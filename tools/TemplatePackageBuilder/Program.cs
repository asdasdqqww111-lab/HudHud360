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
        // Optional selector: first arg "edu" builds the educational EduMaster package, "smart" builds
        // the Smart Inventory package, instead of the default New Warehouse package. Any other first
        // arg is treated as the destination path.
        var edu = args.Length > 0 && args[0] == "edu";
        var smart = args.Length > 0 && args[0] == "smart";
        var hussein = args.Length > 0 && args[0] == "hussein";
        var husseinnew = args.Length > 0 && args[0] == "husseinnew";
        var makhzannew = args.Length > 0 && args[0] == "makhzannew";
        var correspondence = args.Length > 0 && args[0] == "correspondence";
        var destination = args.Length > 0 && !edu && !smart && !hussein && !husseinnew && !makhzannew && !correspondence
            ? args[0]
            : args.Length > 1
                ? args[1]
                : Path.Combine("artifacts", correspondence ? OfficialCorrespondencePackageBuilder.FileName : makhzannew ? MakhzanNewPackageBuilder.FileName : husseinnew ? HusseinNewPackageBuilder.FileName : hussein ? HusseinWarehousePackageBuilder.FileName : smart ? SmartInventoryPackageBuilder.FileName : edu ? EduMasterPackageBuilder.FileName : NewWarehousePackageBuilder.FileName);
        try
        {
            var (path, sha) = correspondence ? OfficialCorrespondencePackageBuilder.Build(destination) : makhzannew ? MakhzanNewPackageBuilder.Build(destination) : husseinnew ? HusseinNewPackageBuilder.Build(destination) : hussein ? HusseinWarehousePackageBuilder.Build(destination) : smart ? SmartInventoryPackageBuilder.Build(destination) : edu ? EduMasterPackageBuilder.Build(destination) : NewWarehousePackageBuilder.Build(destination);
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
            if (correspondence)
            {
                Require(manifestCompact.Contains("\"templateId\":\"OfficialCorrespondence\""), "manifest template id OfficialCorrespondence");
                Require(design.Contains("إصدار وثيقة"), "design contains issue operation");
                Require(design.Contains("DocumentForm"), "design contains document form");
                Require(design.Contains("NumberSequences"), "design contains numbering sequences");
            }
            else if (makhzannew)
            {
                Require(manifestCompact.Contains("\"templateId\":\"MakhzanNew\""), "manifest template id MakhzanNew");
                Require(designCompact.Contains("\"derivedStock\""), "design contains derivedStock def");
                Require(design.Contains("اعتماد تسوية الجرد"), "design contains stocktake adopt operation");
                Require(design.Contains("MovementForm"), "design contains unified movement form");
                Require(design.Contains("ItemLabel"), "design contains item label projection op");
            }
            else if (husseinnew)
            {
                Require(manifestCompact.Contains("\"templateId\":\"HusseinNew\""), "manifest template id HusseinNew");
                Require(design.Contains("اعتماد مستند"), "design contains approve operation");
                Require(design.Contains("StockMovements"), "design contains StockMovements table");
                Require(design.Contains("SignedQty"), "design contains SignedQty field");
                Require(design.Contains("DocumentForm"), "design contains unified document form");
            }
            else if (hussein)
            {
                Require(manifestCompact.Contains("\"templateId\":\"HusseinWarehouse\""), "manifest template id HusseinWarehouse");
                Require(designCompact.Contains("\"derivedStock\""), "design contains derivedStock def");
                Require(design.Contains("StockMovements"), "design contains StockMovements table");
                Require(design.Contains("EffectiveQuantity"), "design contains EffectiveQuantity field");
                Require(design.Contains("MovementForm"), "design contains unified movement form");
            }
            else if (smart)
            {
                Require(manifestCompact.Contains("\"templateId\":\"SmartInventory\""), "manifest template id SmartInventory");
                Require(designCompact.Contains("\"derivedStock\""), "design contains derivedStock def");
                Require(design.Contains("StockMovements"), "design contains StockMovements table");
                Require(design.Contains("AdjustmentReason"), "design contains adjustment reason field");
                Require(design.Contains("BlockGraphs") || designCompact.Contains("\"blockGraphs\""), "design contains block graphs");
                Require(design.Contains("Workflows") || designCompact.Contains("\"workflows\""), "design contains workflows");
            }
            else if (edu)
            {
                Require(manifestCompact.Contains("\"templateId\":\"EduMaster\""), "manifest template id EduMaster");
                Require(designCompact.Contains("\"derivedStock\""), "design contains derivedStock def");
                Require(design.Contains("BookMovements"), "design contains BookMovements table");
                Require(design.Contains("BlockGraphs") || designCompact.Contains("\"blockGraphs\""), "design contains block graphs");
                Require(design.Contains("Workflows") || designCompact.Contains("\"workflows\""), "design contains workflows");
            }
            else
            {
                Require(manifestCompact.Contains("\"templateId\":\"NewWarehouse\""), "manifest template id NewWarehouse");
                Require(designCompact.Contains("\"derivedStock\""), "design contains derivedStock def");
                Require(designCompact.Contains("\"enabled\":true"), "design derivedStock enabled");
                Require(design.Contains("StockMovements"), "design contains StockMovements table");
            }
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
