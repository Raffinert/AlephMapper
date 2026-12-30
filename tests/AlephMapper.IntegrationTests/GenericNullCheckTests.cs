using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

public class GenericValue<T>
{
    public T Value { get; set; } = default!;
}

public class GenericSource
{
    public GenericValue<int> Number { get; set; } = null!;
}

public class GenericTarget
{
    public bool HasValue { get; set; }
}

public static class GenericChecks
{
    public static bool HasValue<T>(GenericValue<T> item) => item.Value is not null;
    public static bool IsSet<T>(T value) => value != null;
}

[Projectable]
public static partial class GenericNullCheckMapper
{
    [Updatable]
    public static GenericTarget Map(GenericSource source) => new() { HasValue = GenericChecks.HasValue(source.Number) };

    public static bool HasId(Department department) => GenericChecks.IsSet(department.Id);
}

public class GenericNullCheckTests
{
    [Test]
    public async Task Null_check_still_reads_the_value()
    {
        var expression = GenericNullCheckMapper.MapExpression();
        var map = expression.Compile();
        var missing = new GenericSource();

        await Assert.That(expression.ToString()).DoesNotContain(nameof(GenericChecks));
        await Assert.That(() => GenericNullCheckMapper.Map(missing)).Throws<NullReferenceException>();
        await Assert.That(() => map(missing)).Throws<NullReferenceException>();
        await Assert.That(() => GenericNullCheckMapper.Map(missing, new GenericTarget())).Throws<NullReferenceException>();
        await Assert.That(map(new GenericSource { Number = new() }).HasValue).IsTrue();
    }

    [Test]
    public async Task Null_check_is_translated_to_SQL()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var expected = await database.Context.Departments.CountAsync();

        var count = await database.Context.Departments.Where(GenericNullCheckMapper.HasIdExpression()).CountAsync();

        await Assert.That(expected).IsGreaterThan(0);
        await Assert.That(count).IsEqualTo(expected);
    }
}
