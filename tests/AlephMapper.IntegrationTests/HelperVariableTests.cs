namespace AlephMapper.IntegrationTests;

public class HelperVariableTests
{
    [Test]
    [Arguments("3", "4", 7, 4.0)]
    [Arguments("3", "x", 3, null)]
    [Arguments("x", "4", 4, 4.0)]
    public async Task Helper_that_declares_a_variable_can_be_inlined_repeatedly(string first, string second, int sum, double? nested)
    {
        var geo = new VariableGeo();
        var target = new VariableTarget { Geo = geo };

        HelperVariableMapper.Map(new VariableSource { First = first, Second = second }, target);

        await Assert.That(target.Sum).IsEqualTo(sum);
        await Assert.That(target.Geo?.Lat).IsEqualTo(nested);
        if (nested is not null) await Assert.That(target.Geo).IsSameReferenceAs(geo);
    }

    [Test]
    public async Task Nested_object_is_created_when_the_target_has_none()
    {
        var target = HelperVariableMapper.Map(new VariableSource { First = "1", Second = "2" }, new VariableTarget());

        await Assert.That(target.Sum).IsEqualTo(3);
        await Assert.That(target.Geo!.Lat).IsEqualTo(2);
    }
}

public class VariableSource
{
    public string First { get; set; } = "";
    public string Second { get; set; } = "";
}

public class VariableTarget
{
    public int Sum { get; set; }
    public VariableGeo? Geo { get; set; }
}

public class VariableGeo
{
    public double Lat { get; set; }
}

public static partial class HelperVariableMapper
{
    [Updatable]
    public static VariableTarget Map(VariableSource source) => new()
    {
        Sum = Parse(source.First) + Parse(source.Second),
        Geo = ToGeo(source.Second)
    };

    private static int Parse(string text) => int.TryParse(text, out var number) ? number : 0;

    private static VariableGeo? ToGeo(string text) => double.TryParse(text, out var number) ? new VariableGeo { Lat = number } : null;
}
