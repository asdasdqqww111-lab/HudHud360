using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Security;

namespace HudHud360.Tests;

[Trait("Category", "UnitTests")]
public class ExpressionTests
{
    private static object? Eval(string e, params (string, object?)[] vars) =>
        ExpressionEvaluator.Evaluate(e, new DictionaryScope(vars.Select(v => new KeyValuePair<string, object?>(v.Item1, v.Item2))));

    [Theory]
    [InlineData("1 + 2 * 3", 7)]
    [InlineData("(1 + 2) * 3", 9)]
    [InlineData("10 / 4", 2.5)]
    [InlineData("ROUND(2.345, 2)", 2.35)]
    [InlineData("IF(5 > 3, 1, 0)", 1)]
    [InlineData("١٢ + ٣", 15)]
    public void Arithmetic_and_functions(string expr, double expected) =>
        Assert.Equal((decimal)expected, Values.Number(Eval(expr)));

    [Fact]
    public void Variables_comparisons_and_logic()
    {
        Assert.True(Values.Truthy(Eval("[Qty] < [Min] AND NOT [Closed]", ("Qty", 3m), ("Min", 5m), ("Closed", false))));
        Assert.Equal("أحمد علي", Eval("[First] & \" \" & [Last]", ("First", "أحمد"), ("Last", "علي")));
    }

    [Fact]
    public void Unknown_functions_and_code_are_rejected()
    {
        Assert.ThrowsAny<Exception>(() => Eval("System.IO.File.Delete(\"x\")"));
        Assert.ThrowsAny<Exception>(() => Eval("DROPTABLE(1)"));
        Assert.ThrowsAny<Exception>(() => Eval("1; DELETE FROM x"));
    }

    [Fact]
    public void Condition_tree_evaluation()
    {
        var cond = ConditionNode.All(ConditionNode.Compare("Status", CompareOp.Equals, "نشط"), ConditionNode.Any(ConditionNode.Compare("Balance", CompareOp.GreaterThan, "100"), ConditionNode.Compare("Vip", CompareOp.Equals, "true")));
        var scope = new DictionaryScope([new("Status", "نشط"), new("Balance", 150m), new("Vip", false)]);
        Assert.True(ConditionEvaluator.Evaluate(cond, scope));
        scope.Set("Balance", 50m);
        Assert.False(ConditionEvaluator.Evaluate(cond, scope));
    }
}

[Trait("Category", "SecurityTests")]
public class SecurityPrimitivesTests
{
    [Fact]
    public void Password_hash_is_salted_and_verifiable()
    {
        PasswordHasher.Iterations = 1000;
        var a = PasswordHasher.Hash("Secret#123"); var b = PasswordHasher.Hash("Secret#123");
        Assert.NotEqual(a, b);
        Assert.True(PasswordHasher.Verify("Secret#123", a));
        Assert.False(PasswordHasher.Verify("secret#123", a));
    }

    [Fact]
    public void Aead_password_roundtrip_and_tamper_detection()
    {
        var data = "بيانات سرية"u8.ToArray();
        var enc = Aead.EncryptWithPassword("pass1234", data);
        Assert.Equal(data, Aead.DecryptWithPassword("pass1234", enc));
        Assert.ThrowsAny<Exception>(() => Aead.DecryptWithPassword("wrong", enc));
        enc[^1] ^= 0xFF;
        Assert.ThrowsAny<Exception>(() => Aead.DecryptWithPassword("pass1234", enc));
    }

    [Fact]
    public void Identifiers_are_validated_and_quoted()
    {
        Assert.True(Identifiers.IsValid("Customers"));
        Assert.False(Identifiers.IsValid("x; DROP TABLE y"));
        Assert.False(Identifiers.IsValid("_hh_users"));
        Assert.Equal("\"Customers\"", Identifiers.Q("Customers"));
    }

    [Fact]
    public void Field_type_catalog_has_30_types_with_arabic_names()
    {
        Assert.Equal(30, Enum.GetValues<FieldType>().Length);
        Assert.All(Enum.GetValues<FieldType>(), t => Assert.True(FieldTypeInfo.ArabicNames.ContainsKey(t)));
    }
}
