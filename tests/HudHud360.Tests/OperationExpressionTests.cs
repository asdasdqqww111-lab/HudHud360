using HudHud360.Core.Common;
using HudHud360.Core.Expressions;

namespace HudHud360.Tests;

[Trait("Category", "UnitTests")]
public class OperationExpressionTests
{
    private static object? Run(string expression, Dictionary<string, object?>? variables = null) =>
        HudHudExpressionLanguage.Evaluate(expression, variables ?? []);

    [Fact]
    public void Documented_equations_share_the_existing_ast_and_evaluator()
    {
        var variables = new Dictionary<string, object?>
        {
            ["Quantity"] = 3, ["UnitPrice"] = 1.25m, ["Total"] = 10m, ["Limit"] = 9m,
            ["Salary"] = 970, ["Allowance"] = 100, ["Deduction"] = 70, ["NetAmount"] = 8.235m,
            ["StartDate"] = new DateTime(2024, 2, 28), ["EndDate"] = new DateTime(2024, 3, 1)
        };
        var ast = HudHudExpressionLanguage.Check("[Quantity] * [UnitPrice]", variables.ToDictionary(p => p.Key, p => p.Value!.GetType()));
        Assert.IsType<BinaryNode>(ast);
        Assert.Equal(3.75m, ExpressionEvaluator.Evaluate(ast, new DictionaryScope(variables)));
        Assert.Equal("مرتفع", Run("IF([Total] > [Limit], \"مرتفع\", \"طبيعي\")", variables));
        Assert.Equal(1000m, Run("([Salary] + [Allowance]) - [Deduction]", variables));
        Assert.Equal(8.24m, Run("ROUND([NetAmount], 2)", variables));
        Assert.Equal(2m, Run("DATEDIFF([StartDate], [EndDate])", variables));
    }

    [Fact]
    public void Dictionary_keys_and_bounded_projections_are_case_insensitive_and_allow_nulls()
    {
        var variables = new Dictionary<string, object?>
        {
            ["Items"] = new List<Dictionary<string, object?>>
            {
                new() { ["Amount"] = 1.23m }, new() { ["amount"] = 2.34m }, new() { ["Amount"] = null }
            },
            ["Order"] = new Dictionary<string, decimal> { ["Tax"] = 3m },
            ["true"] = 12m, ["not"] = 9m, ["سعر الوحدة"] = 5m
        };
        Assert.Equal(3.57m, Run("SUM([Items.Amount])", variables));
        Assert.Equal(2m, Run("COUNT([items.amount])", variables));
        Assert.Equal(6.57m, Run("SUM([Items.Amount]) + [Order.tax]", variables));
        Assert.Equal(8m, Run("[true] - [not] + [سعر الوحدة]", variables));
        variables["Items.Amount"] = 100m;
        Assert.Equal(100m, Run("[Items.Amount]", variables));
    }

    [Fact]
    public void Statistics_consume_lists_and_scalars_and_use_population_variance()
    {
        var values = new Dictionary<string, object?> { ["x"] = new[] { 1m, 3m }, ["w"] = new[] { 1, 3 } };
        Assert.Equal(6m, Run("SUM([x], 2)", values));
        Assert.Equal(2m, Run("MEDIAN([x])", values));
        Assert.Equal(1m, Run("VARIANCE([x])", values));
        Assert.Equal(1m, Run("STDEV([x])", values));
        Assert.Equal(2.5m, Run("WEIGHTEDAVG([x], [w])", values));
        Assert.Equal(new decimal[] { 1, 4 }, Assert.IsType<decimal[]>(Run("CUMSUM([x])", values)));
        Assert.Equal(0m, Run("SUM([x])", new() { ["x"] = Array.Empty<int>() }));
    }

    [Theory]
    [InlineData("TAX(0.1 + 0.2, 15)", "0.045")]
    [InlineData("COMPOUNDINTEREST(1000, 5, 2)", "102.5")]
    [InlineData("SIMPLEINTEREST(1000, 5, 2)", "100")]
    [InlineData("INVOICE(100, 10, 15)", "103.5")]
    [InlineData("ROUND(INSTALLMENT(1000, 12, 1), 2)", "88.85")]
    [InlineData("INSTALLMENT(1200, 12)", "100")]
    [InlineData("DEPRECIATION(1000, 100, 3)", "300")]
    [InlineData("ROUND(2.345, 2, 'even')", "2.34")]
    [InlineData("ROUND(2.345, 2)", "2.35")]
    [InlineData("ROUND(2.341, 2, 'up')", "2.35")]
    [InlineData("2^3^2 - 2 * -2^2", "520")]
    [InlineData("١٫٢٥ * ٢", "2.50")]
    public void Decimal_arithmetic_and_configurable_financial_rules(string expression, string expected) =>
        Assert.Equal(decimal.Parse(expected, Values.Inv), Assert.IsType<decimal>(Run(expression)));

    [Fact]
    public void Logical_control_flow_is_lazy_and_uses_the_supplied_context()
    {
        Assert.Equal("سارة", HudHudExpressionLanguage.Evaluate("IF(HASROLE('admin'), USER(), 1 / 0)", new Dictionary<string, object?>(), "سارة", ["Admin"]));
        Assert.Equal(true, Run("true XOR false AND false"));
        Assert.Equal(true, Run("OR(XOR(true,false), 1 / 0 > 0)"));
        Assert.Equal(false, Run("AND(false, 1 / 0 > 0)"));
        Assert.Equal(9m, Run("SWITCH(2, 1, 1 / 0, 2, 9, 1 / 0)"));
        Assert.Equal(11m, Run("SWITCH('x', 'y', 1 / 0, 11)"));
        Assert.Equal(1m, Run("COALESCE(null, 1, 1 / 0)"));
    }

    [Fact]
    public void Text_conversions_validation_and_safe_regex_are_functional()
    {
        Assert.Equal("a/b/c", Run("JOIN(SPLIT('a,b,c', ','), '/')"));
        Assert.Equal(2m, Run("FIND('Abc','B')"));
        Assert.Equal("12.50", Run("FORMAT(NUMBER('١٢٫٥'), 'F2')"));
        Assert.Equal(true, Run("ISEMAIL('name@example.org') AND ISPHONE('+966123456789')"));
        Assert.Equal(false, Run("ISEMAIL('not@an@email') OR ISPHONE('unknown')"));
        Assert.Equal(true, Run(@"REGEXMATCH('abc123', '^[a-z]+\d+$')"));
        Assert.Equal(false, Run("REGEXMATCH([s], '^(a+)+$')", new() { ["s"] = new string('a', 5000) + "!" }));
    }

    [Fact]
    public void Date_functions_cover_leap_days_iso_weeks_weekends_and_partial_days()
    {
        Assert.Equal(new DateTime(2024, 2, 29), Run("ADDMONTHS(DATE(2024, 1, 31), 1)"));
        Assert.Equal(1m, Run("WEEK('2024-01-01')"));
        Assert.Equal(5m, Run("WORKDAYS('2024-01-01', '2024-01-07')"));
        Assert.Equal(-5m, Run("WORKDAYS('2024-01-07', '2024-01-01')"));
        Assert.Equal(0.5m, Run("DURATION('2024-01-01', '2024-01-01 12:00')"));
        Assert.Equal(true, Run("ISEXPIRED(DUEDATE('2024-01-01', 1), '2024-01-03')"));
    }

    [Fact]
    public void Static_check_is_schema_aware_and_does_not_evaluate_data()
    {
        var types = new Dictionary<string, Type>
        {
            ["amount"] = typeof(decimal?), ["Name"] = typeof(string), ["Flag"] = typeof(bool),
            ["Items"] = typeof(List<Dictionary<string, object?>>), ["Created"] = typeof(DateOnly)
        };
        HudHudExpressionLanguage.Check("IF([Flag], SUM([Items.Amount]) * [Amount], 1 / 0)", types);
        HudHudExpressionLanguage.Check("DATEADD(Created, 1)", types);
        foreach (var invalid in new[] { "Name * 2", "Flag + 1", "Amount > Flag", "ROUND(Name, 2)", "[Unknown]", "[Name.Length]", "Amount AND Flag", "DATEADD(Amount, 1)", "[Items.Amount] / 2", "IF(true, 1, LOWER(Amount))" })
            Assert.Throws<HudHudException>(() => HudHudExpressionLanguage.Check(invalid, types));
    }

    [Theory]
    [InlineData("Eval('x')")]
    [InlineData("System.IO.File.Delete('x')")]
    [InlineData("[Order].GetType()")]
    [InlineData("[SUM](1)")]
    [InlineData("IF(true, 1, ROUND())")]
    [InlineData("IF(1, 2, 3)")]
    [InlineData("SWITCH(1, 2, 3, 4, 5)")]
    [InlineData("'abc' * 2")]
    [InlineData("[Items..Amount]")]
    public void Malformed_or_unsafe_programs_fail_before_execution(string expression) =>
        Assert.Throws<HudHudException>(() => HudHudExpressionLanguage.Check(expression));

    [Theory]
    [InlineData("REGEXMATCH('x', '(?=x)')")]
    [InlineData("REGEXMATCH('x', '[')")]
    [InlineData("FORMAT(1, 'F999999999')")]
    [InlineData("1 / 0")]
    [InlineData("INSTALLMENT(100, 0)")]
    [InlineData("COMPOUNDINTEREST(123, 12, 2.5)")]
    [InlineData("ROUND(1,2,'invalid')")]
    [InlineData("2^10001")]
    public void Invalid_runtime_values_have_expression_errors(string expression) =>
        Assert.Throws<HudHudException>(() => Run(expression));

    [Fact]
    public void Limits_prevent_excessive_depth_projection_text_growth_and_member_access()
    {
        Assert.Throws<HudHudException>(() => Run(string.Join(" + ", Enumerable.Repeat("1", 100))));
        Assert.Throws<HudHudException>(() => Run(new string('(', 100) + "1" + new string(')', 100)));
        Assert.Throws<HudHudException>(() => Run("SUM([x])", new() { ["x"] = new decimal[10_001] }));
        Assert.Throws<HudHudException>(() => Run("SUM([x.Amount])", new() { ["x"] = new object[10_001] }));
        Assert.Throws<HudHudException>(() => Run("[x.Amount]", new() { ["x"] = new { Amount = 5m } }));
        Assert.Throws<HudHudException>(() => Run("[x.Missing]", new() { ["x"] = new Dictionary<string, object?>() }));
        Assert.Throws<HudHudException>(() => Run("REPLACE(x, 'a', x)", new() { ["x"] = new string('a', 1000) }));
        Assert.Throws<HudHudException>(() => Run("REGEXMATCH('x', p)", new() { ["p"] = new string('a', 513) }));
    }

    [Fact]
    public void Catalog_exposes_all_new_categories_with_help()
    {
        var functions = ExpressionFunctions.All.ToDictionary(f => f.Name, f => f.Help);
        foreach (var name in new[] { "MEDIAN", "STDEV", "VARIANCE", "WEIGHTEDAVG", "CUMSUM", "TAX", "INVOICE", "INSTALLMENT", "COMPOUNDINTEREST", "ROUND", "SWITCH", "XOR", "ISEMAIL", "ISPHONE", "SPLIT", "REGEXMATCH", "WORKDAYS", "DUEDATE", "ISEXPIRED" })
            Assert.StartsWith(name + "(", functions[name]);
    }
}
