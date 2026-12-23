using Domain;
using Xunit;

namespace Template.Tests;

public sealed class InventoryCodingRulesTests
{
    private static InventoryCodingDraft Valid(params InventoryAttributeDraft[] attributes) => new(
        "-", true,
        new InventorySerialDraft(true, "numeric", 4),
        2, 2,
        new InventoryRulesDraft(false, true, false, true, true),
        [new InventoryLayerDraft(null, "گروه اصلی", "numeric", 2)],
        attributes);

    private static InventoryAttributeDraft Flat(string title, string kind, int length, params InventoryValueDraft[] values) =>
        new(null, title, kind, length, false, values, []);

    private static InventoryAttributeDraft Tree(int length, params int[] levels) =>
        new(null, "مدل", "alphanumeric", length, true, [],
            levels.Select((size, index) => new InventoryLayerDraft(null, $"سطح {index}", "alphanumeric", size)).ToList());

    [Fact]
    public void ValidDraft_HasNoErrors() =>
        Assert.Empty(InventoryCodingRules.Validate(Valid(Flat("رنگ", "numeric", 2, new InventoryValueDraft(null, "سفید", "۰۱")), Tree(4, 1, 1, 2))));

    [Fact]
    public void TreeLevelsLongerThanTheAttributeCode_AreRejected() =>
        Assert.Contains("از طول کد", Assert.Single(InventoryCodingRules.Validate(Valid(Tree(3, 1, 1, 2)))), StringComparison.Ordinal);

    [Fact]
    public void EmptyAndDuplicateTitles_AreRejected()
    {
        Assert.NotEmpty(InventoryCodingRules.Validate(Valid(Flat("  ", "numeric", 2))));
        // Arabic and Persian spellings of the same letter are one title.
        Assert.NotEmpty(InventoryCodingRules.Validate(Valid(Flat("کیفیت", "numeric", 2), Flat("كيفيت", "numeric", 2))));
    }

    [Theory]
    [InlineData("numeric", "A1")]
    [InlineData("alpha", "1")]
    [InlineData("alphanumeric", "ا")]
    [InlineData("numeric", "123")]
    [InlineData("numeric", "")]
    public void ValueCodeNotMatchingTheAttribute_IsRejected(string kind, string code) =>
        Assert.NotEmpty(InventoryCodingRules.Validate(Valid(Flat("رنگ", kind, 2, new InventoryValueDraft(null, "سفید", code)))));

    [Fact]
    public void ValueCodesAreUniqueIgnoringCaseAndDigitScript()
    {
        var errors = InventoryCodingRules.Validate(Valid(Flat("رنگ", "alphanumeric", 2,
            new InventoryValueDraft(null, "سفید", "a1"), new InventoryValueDraft(null, "سیاه", "A۱"))));
        Assert.Contains("تکراری", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Fact]
    public void LimitsAreEnforced()
    {
        var draft = Valid() with
        {
            Layers = Enumerable.Range(1, 11).Select(i => new InventoryLayerDraft(null, $"لایه {i}", "numeric", 1)).ToList(),
            Attributes = Enumerable.Range(1, 11).Select(i => Flat($"ویژگی {i}", "numeric", 2)).ToList(),
            ItemSerial = new InventorySerialDraft(true, "numeric", 7),
            WarehouseCodeLength = 0,
            Separator = "#",
        };
        Assert.Equal(5, InventoryCodingRules.Validate(draft).Count);
        Assert.NotEmpty(InventoryCodingRules.Validate(Valid(Tree(20, Enumerable.Repeat(1, 11).ToArray()))));
    }

    [Fact]
    public void ARepeatedRowId_IsRejected()
    {
        var id = Guid.NewGuid();
        var errors = InventoryCodingRules.Validate(Valid(Flat("رنگ", "numeric", 2,
            new InventoryValueDraft(id, "سفید", "99"), new InventoryValueDraft(id, "سیاه", "01"))));
        Assert.Contains("تکراری", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Fact]
    public void OversizedTextIsNotRepeatedInTheMessages()
    {
        var huge = new string('9', 5_000);
        var errors = InventoryCodingRules.Validate(Valid(Flat(huge, "numeric", 2,
            Enumerable.Range(0, 50).Select(_ => new InventoryValueDraft(null, "", huge)).ToArray())));
        Assert.NotEmpty(errors);
        Assert.All(errors, x => Assert.True(x.Length < 200, x));
    }

    [Fact]
    public void CodingSignature_IgnoresTitlesAndAttributes_ButNotTheCoding()
    {
        var draft = Valid(Flat("رنگ", "numeric", 2));
        var signature = InventoryCodingRules.CodingSignature(draft);
        var layer = draft.Layers![0];

        Assert.Equal(signature, InventoryCodingRules.CodingSignature(Valid() with { Layers = [layer with { Title = "گروه" }] }));
        Assert.NotEqual(signature, InventoryCodingRules.CodingSignature(draft with { Layers = [layer with { Length = 3 }] }));
        Assert.NotEqual(signature, InventoryCodingRules.CodingSignature(draft with { Separator = "." }));
        Assert.NotEqual(signature, InventoryCodingRules.CodingSignature(draft with { ItemSerial = new InventorySerialDraft(true, "numeric", 5) }));
        // A disabled serial still keeps its stored kind and length.
        Assert.NotEqual(
            InventoryCodingRules.CodingSignature(draft with { ItemSerial = new InventorySerialDraft(false, "numeric", 4) }),
            InventoryCodingRules.CodingSignature(draft with { ItemSerial = new InventorySerialDraft(false, "numeric", 5) }));
    }

    [Fact]
    public void KeepsStructure_AllowsTitlesAndNewValues_ButNotCodeChangesOrRemoval()
    {
        var white = new InventoryValueDraft(Guid.NewGuid(), "سفید", "01");
        var flat = Flat("رنگ", "numeric", 2, white) with { Id = Guid.NewGuid() };
        Assert.True(InventoryCodingRules.KeepsStructure(flat, flat with { Title = "رنگ بدنه", Values = [new(null, "سیاه", "02"), white with { Code = "۰۱" }] }));
        Assert.False(InventoryCodingRules.KeepsStructure(flat, null));
        Assert.False(InventoryCodingRules.KeepsStructure(flat, flat with { Length = 3 }));
        Assert.False(InventoryCodingRules.KeepsStructure(flat, flat with { Values = [] }));
        Assert.False(InventoryCodingRules.KeepsStructure(flat, flat with { Values = [white with { Code = "03" }] }));

        var tree = Tree(4, 1, 1);
        Assert.True(InventoryCodingRules.KeepsStructure(tree, tree with { Levels = tree.Levels!.Select(x => x with { Title = x.Title + "!" }).ToList() }));
        Assert.False(InventoryCodingRules.KeepsStructure(tree, Tree(4, 1, 1, 1)));
    }
}
