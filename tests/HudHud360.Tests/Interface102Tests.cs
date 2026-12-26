using System.Diagnostics;
using Dapper;
using HudHud360.Core.Localization;
using HudHud360.Core.Validation;
using HudHud360.Domain.Security;
using HudHud360.Security;
using Xunit.Abstractions;

namespace HudHud360.Tests;

public class Interface102Tests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(" إِدَارَةُ الـمبيعات ١٢ ","ادارة المبيعات 12")]
    [InlineData("العملاء ۰۷", "العملاء 07")]
    [InlineData("Reports", "report")]
    [InlineData("مُسْتَوى", "مستوي")]
    public void Caption_matches_without_altering_source(string caption, string search) =>
        Assert.True(CaptionSearch.Matches(caption, CaptionSearch.Key(search)));

    [Theory]
    [InlineData(320, 1)] [InlineData(480, 2)] [InlineData(800, 3)] [InlineData(1200, 4)]
    public void Fields_stay_inside_responsive_grid(int width, int expected)
    {
        int n = AdaptiveFields.Columns(4, width);
        Assert.Equal(expected, n);
        var original = new[] { 1, 2, 1, 4, 2, 1, 1 };
        var cells = AdaptiveFields.Arrange(n, original).ToList();
        Assert.Equal(original.Length, cells.Count);
        Assert.Equal(n, cells[3].Span);
        var previousEnd = 0;
        foreach (var (r, c, span) in cells)
        {
            Assert.True(c+span <= n);
            Assert.True(r*n+c >= previousEnd);
            previousEnd = r*n+c+span;
        }
    }

    [Fact]
    public void Batch_respects_rows_hidden_fields_and_deleted_attachments()
    {
        using var env = new TestEnv();
        var (_,sys,admin) = env.NewSystem(); var table=TestEnv.AddCustomers(sys,admin);
        var id=sys.Records.Save(admin,table,null,new Dictionary<string,object?> { ["Name"]="Alpha" }).Id;
        var path=Path.Combine(env.Root,"report.txt"); File.WriteAllText(path,"alpha");
        var field=table.Field("Name")!.Id;
        var file=sys.Attachments.Add(admin,path,table.Id,id,field);
        string[] requested = [file.Id,file.Id,"missing"];
        Assert.Equal("report.txt",Assert.Single(sys.Attachments.DisplayNames(admin,table.Id,requested)).Value);
        var role=new RoleDef { Name="Member" };
        var access=new TableAccess { Permissions=TablePermission.View };
        role.Permissions.Tables[table.Id]=access;
        UserSession Actor() => new(new UserAccount { Id="other",UserName="other" }, [role]);
        Assert.Single(sys.Attachments.DisplayNames(Actor(),table.Id,requested));
        access.Fields[field]=FieldAccess.Hidden;
        Assert.Empty(sys.Attachments.DisplayNames(Actor(),table.Id,requested));
        access.Fields.Clear(); access.Scope=RecordScope.Own;
        Assert.Empty(sys.Attachments.DisplayNames(Actor(),table.Id,requested));
        sys.Attachments.Delete(admin,file.Id);
        Assert.Empty(sys.Attachments.DisplayNames(admin,table.Id,requested));
    }

    [Fact]
    public void Batch_names_match_legacy_for_1000_attachments()
    {
        using var env = new TestEnv();
        var (_,sys,admin) = env.NewSystem(); var table=TestEnv.AddCustomers(sys,admin);
        var id=sys.Records.Save(admin,table,null,new Dictionary<string,object?> { ["Name"]="Tester" }).Id;
        using var db=sys.Context.Db.Open();
        db.Execute("""
        WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<1000)
        INSERT INTO _hh_attachments(id,table_id,record_id,file_name,stored_path,size,sha256,added_at)
        SELECT 'file-'||n,@tid,@id,'name-'||n,'test/'||n,1,'unused','2026-01-01' FROM numbers;
        """,new {tid=table.Id,id});
        var ids=Enumerable.Range(1,1000).Select(i=>"file-"+i).ToArray();
        var svc=sys.Attachments; _=svc.Get(ids[0]); _=svc.DisplayNames(admin,table.Id,ids);
        var before=new List<double>();var after=new List<double>();
        for(int i=0;i<5;i++)
        {
            var sw=Stopwatch.StartNew(); var legacy=ids.Select(k=>svc.Get(k)!.FileName).ToArray();
            before.Add(sw.Elapsed.TotalMilliseconds);sw.Restart();
            var current=svc.DisplayNames(admin,table.Id,ids);
            var names=ids.Select(k=>current[k]).ToArray();after.Add(sw.Elapsed.TotalMilliseconds);
            Assert.Equal(legacy,names);
        }
        output.WriteLine($"1000 attachment labels, 1 visible row, median of 5 in ms: legacy={before.Order().ElementAt(2):F2} batch={after.Order().ElementAt(2):F2}");
    }
}
