using Xunit;

namespace ShareFileWatch;

public sealed class TrialReconcileTests
{
    private static TrialCase Row(string n, string title, string procedure = "接続", string criteria = "100ms") =>
        new("1-2-3-" + n, "大", "中", "小", title, procedure, criteria);

    [Fact]
    public void RenumberMatchesPreviousCsvAndKeepsWorkspaceEdit()
    {
        var imported = TrialReconcile.NewItem(Row("2", "通信"));
        var local = TrialReconcile.Revise(imported, imported with { Procedure = "再接続" });
        var run = new TrialRun { Number = 1, Specification = imported, Completed = DateTimeOffset.UtcNow, Verdict = "合格" };
        var p = new TrialProject { Source = [imported], Cases = [local], Runs = { [local.Key] = [run] } };
        var plan = TrialReconcile.Plan(p, [Row("2", "設定"), Row("3", "通信")]);
        Assert.Equal(new string?[] { null, local.Key }, plan.Matches);
        var next = TrialReconcile.Apply(p, plan, ["", local.Key], new HashSet<string>(), new HashSet<int>());
        Assert.Equal(local.Key, next.Cases[1].Key);
        Assert.Equal("1-2-3-3", next.Cases[1].Id);
        Assert.Equal("再接続", next.Cases[1].Procedure);
        Assert.Equal("接続", next.Source[1].Procedure);
        Assert.Equal("1-2-3-2", next.Runs[local.Key].Single().Specification!.Id);
        Assert.Null(TrialReconcile.Latest(next.Cases[1], [run]));
    }

    [Fact]
    public void IdenticalDescriptionsAreNotGuessedAndCannotBeAssignedTwice()
    {
        var a = TrialReconcile.NewItem(Row("1", "通信"));
        var b = TrialReconcile.NewItem(Row("2", "通信"));
        var p = new TrialProject { Cases = [a,b], Source = [a,b] };
        var plan = TrialReconcile.Plan(p, [Row("2", "通信"), Row("3", "通信")]);
        Assert.All(plan.Matches, x => Assert.Null(x));
        Assert.Throws<IOException>(() => TrialReconcile.Apply(p, plan, [a.Key,a.Key], new HashSet<string>(), new HashSet<int>()));
        Assert.Throws<IOException>(() => TrialReconcile.Apply(p, plan, [a.Key,""], new HashSet<string>(), new HashSet<int>()));
        Assert.Single(TrialReconcile.Apply(p, plan, [a.Key,""], new HashSet<string> { b.Key }, new HashSet<int>()).Archived);
    }
}
