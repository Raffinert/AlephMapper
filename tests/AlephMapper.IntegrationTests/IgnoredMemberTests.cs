namespace AlephMapper.IntegrationTests;

public class IgnoredMemberTests
{
    [Test]
    public async Task Update_keeps_the_ignored_member_and_creation_sets_it()
    {
        var source = new PatternRow { Id = 5, Name = "new" };
        var existing = new PatternItemView { Id = 1, Name = "old" };

        var updated = IgnoringMapper.Map(source, existing);

        await Assert.That(updated).IsSameReferenceAs(existing);
        await Assert.That(updated.Id).IsEqualTo(1);
        await Assert.That(updated.Name).IsEqualTo("new");
        await Assert.That(IgnoringMapper.Map(source, null!).Id).IsEqualTo(5);
    }
}

public class PatternItemView
{
    public int Id { get; init; }
    public string? Name { get; set; }
}

public static partial class IgnoringMapper
{
    [Updatable(Ignore = new[] { nameof(PatternItemView.Id) })]
    public static PatternItemView Map(PatternRow row) => new() { Id = row.Id, Name = row.Name };
}
