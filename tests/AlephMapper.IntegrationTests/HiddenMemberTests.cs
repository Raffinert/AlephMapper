namespace AlephMapper.IntegrationTests;

/// <summary>A derived type can declare a member with the name of an inherited one. Inlined code must still read the inherited one.</summary>
public class HiddenMemberTests
{
    private static readonly HidingRow Row = new() { Value = 7, Child = new HidingRow { Value = 9 } };

    [Test]
    public async Task Expression_reads_the_same_members_as_the_method()
    {
        ((HiddenRow)Row).Value = 1;
        ((HiddenRow)Row.Child!).Value = 2;

        var expected = HiddenMapper.Map(Row);
        var actual = HiddenMapper.MapExpression().Compile()(Row);

        await Assert.That(actual).IsEqualTo(expected);
        await Assert.That(actual).IsEqualTo(new HiddenDto { Total = 2, Twice = 4, Child = 4, Helper = 1, Nested = 2, Overload = "base" });
    }
}

public class HiddenRow
{
    public int Value { get; set; }
    public int Total => Value * 2;
    public int Twice => Total * 2;
    public string Overload => HiddenHelpers.Name(this);
}

public class HidingRow : HiddenRow
{
    public new int Value { get; set; }
    public HidingRow? Child { get; set; }
}

public static class HiddenHelpers
{
    public static int Read(HiddenRow row) => row.Value;
    public static int ReadTotal(HiddenRow row) => row.Total;
    public static string Name(HiddenRow row) { for (; ; ) return "base"; }
    public static string Name(HidingRow row) { for (; ; ) return "derived"; }
}

public record HiddenDto
{
    public int Total { get; set; }
    public int Twice { get; set; }
    public int? Child { get; set; }
    public int Helper { get; set; }
    public int Nested { get; set; }
    public string? Overload { get; set; }
}

public static partial class HiddenMapper
{
    [Projectable]
    public static HiddenDto Map(HidingRow row) => new()
    {
        Total = row.Total, Twice = row.Twice, Child = row.Child?.Total, Helper = HiddenHelpers.Read(row), Nested = HiddenHelpers.ReadTotal(row),
        Overload = row.Overload
    };
}
