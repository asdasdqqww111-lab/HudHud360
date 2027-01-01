using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Windows;
using HudHud360.App.Infrastructure;
using HudHud360.App.Office;
using HudHud360.App.ReportStudio;
using HudHud360.App.Runtime;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Design;
using Syncfusion.Data;
using Syncfusion.UI.Xaml.Grid;
using static HudHud360.WindowsSmoke.Wpf;

namespace HudHud360.WindowsSmoke;

/// <summary>
/// Windows smoke for the production SfDataGrid inside <see cref="RecordGrid"/>: builds a real
/// table + records through the engines, hosts the grid, and verifies server-sort merging,
/// typed projection, selection, page summary, conditional-formatting hookup, TSV copy content,
/// and per-user column-state persistence (including survival across theme switches).
/// </summary>
internal static class SfDataGridSmoke
{
    public static void Run(string systemId, ThemeService theme)
    {
        var session = SystemSessions.Acquire(systemId) ?? throw new InvalidOperationException("Smoke system open failed");
        try
        {
            // Arrange: real persisted table (dynamic fields) + records via the existing engines.
            var d = session.Sys.Context.CloneDesign();
            var t = DesignOps.AddTable(d, "أصناف الاختبار", "SmokeItems", withNameField: false);
            DesignOps.AddField(d, t, "الاسم", FieldType.ShortText, name: "Name");
            DesignOps.AddField(d, t, "الكمية", FieldType.Integer, name: "Qty");
            DesignOps.AddField(d, t, "السعر", FieldType.Money, name: "Price");
            DesignOps.AddField(d, t, "مفعل", FieldType.Boolean, name: "Active");
            DesignOps.AddField(d, t, "الاستحقاق", FieldType.Date, name: "Due");
            DesignOps.Scaffold(d, t);
            session.Sys.Context.SaveDesign(d, session.User);
            t = session.Sys.Context.Design.Table("SmokeItems") ?? throw new InvalidOperationException("Smoke table missing after save");

            var id1 = session.Sys.Records.Save(session.User, t, null,
                new Dictionary<string, object?> { ["Name"] = "ألف", ["Qty"] = 3, ["Price"] = 10.5m, ["Active"] = true, ["Due"] = new DateTime(2026, 1, 2) }).Id;
            var id2 = session.Sys.Records.Save(session.User, t, null,
                new Dictionary<string, object?> { ["Name"] = "باء", ["Qty"] = 1, ["Price"] = -4m, ["Active"] = false, ["Due"] = new DateTime(2026, 2, 3) }).Id;

            var grid1 = new RecordGrid(session, t, null, null, toolbar: true);
            var window = new HhWindow("SfDataGrid smoke", 1100, 620) { Content = grid1, ShowInTaskbar = false };
            window.Show();
            Pump();
            grid1.Reload();
            Pump();
            var sf = Visuals<SfDataGrid>(window).Single();

            // Grid capabilities wired in RecordGrid.
            Require(sf.AllowDraggingColumns && sf.AllowResizingColumns && sf.ShowSortNumbers, "SfDataGrid sort/drag/resize flags missing");
            Require(sf.SelectionMode == GridSelectionMode.Extended, "SfDataGrid Extended selection missing");
            Require(sf.FrozenColumnCount == 1, "SfDataGrid frozen ID column missing");
            Require(sf.ContextMenu != null, "SfDataGrid context menu missing");
            Require(sf.Columns.Count == 7, $"Expected 7 columns (id + 5 fields + updated), found {sf.Columns.Count}");
            Require(sf.Columns["Price"].CellStyleSelector != null, "Numeric conditional formatting not wired");
            Require(sf.Columns["Name"].CellStyleSelector == null, "Text column unexpectedly has a cell style selector");

            // Page summary row: one sum per numeric field + record count, labelled as page-local in UI text.
            Require(sf.TableSummaryRows.Count == 1, "Table summary row missing");
            var summary = sf.TableSummaryRows[0] as GridTableSummaryRow;
            Require(summary != null && summary.SummaryColumns.Count == 3, "Expected sums for Qty/Price plus count");

            // Typed projection + selection through the public surface.
            var dt = sf.ItemsSource as DataTable;
            Require(dt != null && dt.Rows.Count == 2, "Projected DataTable should contain the 2 smoke records");
            sf.SelectedItem = dt!.DefaultView[0];
            Pump();
            Require(grid1.SelectedId == id2, $"Expected latest record {id2} selected (default sort), got {grid1.SelectedId}");

            // Server-side multi-sort merge (engine-level: Records.List receives these specs).
            var merged = RecordGrid.MergeServerSort(
                [new SortSpec { Path = "Name" }],
                [new SortColumnDescription { ColumnName = "Price", SortDirection = ListSortDirection.Descending }],
                []);
            Require(merged.Count == 2 && merged[0].Path == "Name" && merged[1].Path == "Price" && merged[1].Descending, "Multi-sort merge failed");
            var toggled = RecordGrid.MergeServerSort(merged,
                [new SortColumnDescription { ColumnName = "Name", SortDirection = ListSortDirection.Descending }], []);
            Require(toggled.Count == 2 && toggled[0].Descending, "Sort direction toggle failed");
            var removed = RecordGrid.MergeServerSort(toggled, [],
                [new SortColumnDescription { ColumnName = "Name" }]);
            Require(removed.Count == 1 && removed[0].Path == "Price", "Sort removal failed");

            // Conditional-format predicate.
            Require(RecordGrid.IsNegativeNumber(-4.0) && RecordGrid.IsNegativeNumber(-1m) && RecordGrid.IsNegativeNumber(-2L), "Negative-number predicate failed");
            Require(!RecordGrid.IsNegativeNumber(0) && !RecordGrid.IsNegativeNumber(null) && !RecordGrid.IsNegativeNumber(DBNull.Value), "Negative-number predicate false positive");

            // TSV copy content (deterministic formatter; clipboard call itself is best-effort).
            grid1.CopySelection();
            Pump();
            var tsvTable = new DataTable();
            tsvTable.Columns.Add("Name", typeof(string));
            tsvTable.Columns.Add("Qty", typeof(double));
            tsvTable.Rows.Add("a\tb", 2d);
            tsvTable.Rows.Add("c", DBNull.Value);
            var tsv = RecordGrid.FormatTsv(tsvTable.DefaultView.Cast<DataRowView>(), ["Name", "Qty"], ["الاسم", "الكمية"]);
            Require(tsv.StartsWith("الاسم\tالكمية"), "TSV header missing");
            Require(tsv.Contains("a b\t2"), "TSV sanitising failed");

            // Column-state persistence: resize + hide, save, switch themes, reopen a fresh grid.
            sf.Columns["Price"].Width = 222;
            sf.Columns["Due"].IsHidden = true;
            grid1.SaveColumnState();
            var prefsJson = session.Sys.Users.GetPreference(session.User, "recordgrid.columns:" + t.Id);
            Require(!string.IsNullOrWhiteSpace(prefsJson), "Column state was not persisted");
            theme.ApplyPlatform(false);
            Pump();
            theme.ApplyPlatform(true);
            Pump();
            Require(session.Sys.Users.GetPreference(session.User, "recordgrid.columns:" + t.Id) == prefsJson, "Theme switch erased column state");
            Require(sf.ActualWidth > 0, "Grid did not render after theme switch");

            // RTL -> LTR re-render.
            window.FlowDirection = FlowDirection.LeftToRight;
            Pump();
            Require(sf.ActualWidth > 0 && sf.Columns.Count == 7, "Grid broke in LTR");
            window.FlowDirection = FlowDirection.RightToLeft;
            Pump();

            var grid2 = new RecordGrid(session, t, null, null, toolbar: true);
            var window2 = new HhWindow("SfDataGrid smoke 2", 1100, 620) { Content = grid2, ShowInTaskbar = false };
            window2.Show();
            Pump();
            var sf2 = Visuals<SfDataGrid>(window2).Single();
            Require(Math.Abs(sf2.Columns["Price"].Width - 222) < 0.5, "Persisted column width not applied on reopen");
            Require(sf2.Columns["Due"].IsHidden, "Persisted hidden column not applied on reopen");

            // Reload timing is reported (not asserted) for the engineering record.
            var sw = Stopwatch.StartNew();
            grid2.Reload();
            Pump();
            sw.Stop();
            Console.WriteLine($"SfDataGrid smoke: reload of 2 rows took {sw.ElapsedMilliseconds} ms");

            // Audit fixes: sort toggle preserves priority position; TSV blocks formula injection.
            var posToggled = RecordGrid.MergeServerSort(
                [new SortSpec { Path = "Name" }, new SortSpec { Path = "Price" }],
                [new SortColumnDescription { ColumnName = "Name", SortDirection = ListSortDirection.Descending }],
                []);
            Require(posToggled.Count == 2 && posToggled[0].Path == "Name" && posToggled[0].Descending && posToggled[1].Path == "Price",
                "Sort toggle must preserve column priority");
            var guardTable = new DataTable();
            guardTable.Columns.Add("Name", typeof(string));
            guardTable.Columns.Add("Qty", typeof(double));
            guardTable.Rows.Add("=1+1", -4d);
            var guardTsv = RecordGrid.FormatTsv(guardTable.DefaultView.Cast<DataRowView>(), ["Name", "Qty"], ["الاسم", "الكمية"]);
            Require(guardTsv.Contains("'=1+1\t-4"), "TSV formula-injection guard failed");

            // QueryGrid (SfDataGrid) over a real engine query on the smoke table.
            var dq = session.Sys.Context.CloneDesign();
            dq.Queries.Add(new QueryDef
            {
                Name = "SmokeQuery",
                TableId = t.Id,
                Limit = 100,
                Columns = [new() { Field = "Name" }, new() { Field = "Qty" }, new() { Field = "Price" }, new() { Field = "Due" }, new() { Field = "Active" }]
            });
            session.Sys.Context.SaveDesign(dq, session.User);
            var smokeQuery = session.Sys.Context.Design.Queries.First(q => q.Name == "SmokeQuery");
            var queryResult = session.Sys.Queries.Run(session.User, smokeQuery);
            Require(queryResult.Rows.Count == 2, $"Engine query should return 2 rows, found {queryResult.Rows.Count}");

            var qg = QueryGrid.Create();
            QueryGrid.Attach(qg, session, "querygrid.columns:smoke");
            var qWindow = new HhWindow("SfDataGrid query smoke", 1000, 560) { Content = qg, ShowInTaskbar = false };
            qWindow.Show();
            Pump();
            QueryGrid.Fill(qg, queryResult, 1, rowNumbers: true);
            Pump();
            Require(qg.Columns.Count == 6, $"QueryGrid should have row-number + 5 columns, found {qg.Columns.Count}");
            Require(qg.FrozenColumnCount == 1, "QueryGrid row-number column should be frozen");
            var qdt = qg.ItemsSource as DataTable;
            Require(qdt != null && qdt.Rows.Count == 2, "QueryGrid projection should contain the 2 engine rows");
            Require(qdt!.Columns["__c2"].DataType == typeof(double), "Price should project to a double column");
            Require(qg.Columns["__c2"].CellStyleSelector != null, "QueryGrid numeric conditional formatting not wired");

            // Layout persistence across refill + a fresh grid instance (state lives in the DB, not memory).
            qg.Columns["__c2"].Width = 231;
            qg.Columns["__c4"].IsHidden = true;
            qWindow.Close();
            Pump();
            var qg2 = QueryGrid.Create();
            QueryGrid.Attach(qg2, session, "querygrid.columns:smoke");
            var qWindow2 = new HhWindow("SfDataGrid query smoke 2", 1000, 560) { Content = qg2, ShowInTaskbar = false };
            qWindow2.Show();
            Pump();
            QueryGrid.Fill(qg2, queryResult, 1, rowNumbers: true);
            Pump();
            Require(Math.Abs(qg2.Columns["__c2"].Width - 231) < 0.5, "QueryGrid persisted width not applied");
            Require(qg2.Columns["__c4"].IsHidden, "QueryGrid persisted hidden column not applied");

            // Empty results project cleanly.
            QueryGrid.Fill(qg2, queryResult with { Rows = [] }, 1, rowNumbers: true);
            Pump();
            var qdt2 = qg2.ItemsSource as DataTable;
            Require(qdt2 != null && qdt2.Rows.Count == 0, "Empty query result should project 0 rows");
            qWindow2.Close();
            Pump();

            // Migrated listing surfaces host an SfDataGrid (construct + show + close).
            var tasksWindow = new HhWindow("Tasks smoke", 1000, 560) { Content = new TasksView(session), ShowInTaskbar = false };
            tasksWindow.Show(); Pump();
            Require(Visuals<SfDataGrid>(tasksWindow).Any(), "TasksView should host an SfDataGrid");
            tasksWindow.Close(); Pump();

            if (session.User.Has(HudHud360.Domain.Security.SystemPermission.ViewAudit))
            {
                var auditWindow = new HhWindow("Audit smoke", 1000, 560) { Content = new AuditView(session), ShowInTaskbar = false };
                auditWindow.Show(); Pump();
                Require(Visuals<SfDataGrid>(auditWindow).Any(), "AuditView should host an SfDataGrid");
                auditWindow.Close(); Pump();
            }

            var attachmentsWindow = new HhWindow("Attachments smoke", 900, 500) { Content = new AttachmentsPanel(session, t, id1), ShowInTaskbar = false };
            attachmentsWindow.Show(); Pump();
            Require(Visuals<SfDataGrid>(attachmentsWindow).Any(), "AttachmentsPanel should host an SfDataGrid");
            attachmentsWindow.Close(); Pump();

            var officeWindow = new HhWindow("Office files smoke", 1000, 560) { Content = new OfficeFilesView(session), ShowInTaskbar = false };
            officeWindow.Show(); Pump();
            Require(Visuals<SfDataGrid>(officeWindow).Any(), "OfficeFilesView should host an SfDataGrid");
            officeWindow.Close(); Pump();

            var libraryWindow = new HhWindow("Report library smoke", 1100, 620) { Content = new ReportLibraryView(new ReportServices(session), (_, _, _) => { }), ShowInTaskbar = false };
            libraryWindow.Show(); Pump();
            Require(Visuals<SfDataGrid>(libraryWindow).Any(), "ReportLibraryView should host an SfDataGrid");
            libraryWindow.Close(); Pump();

            // Typed (POCO) TSV copy formatter: header, tab sanitising and the formula-injection guard.
            var pocoRows = new List<PocoSmokeRow> { new("=ألف", 3), new("باء\tc", 1) };
            var pocoTsv = SfGridCopy.FormatObjectsTsv(pocoRows.Cast<object>(), ["Name", "Qty"], ["الاسم", "الكمية"]);
            Require(pocoTsv.StartsWith("الاسم\tالكمية"), "POCO TSV header missing");
            Require(pocoTsv.Contains("'=ألف\t3"), "POCO TSV formula guard failed");
            Require(pocoTsv.Contains("باء c\t1"), "POCO TSV sanitising failed");

            window2.Close();
            window.Close();
            Pump();
            _ = id1;
        }
        finally
        {
            SystemSessions.Release(session);
        }
    }

    private sealed record PocoSmokeRow(string Name, int Qty);
}
