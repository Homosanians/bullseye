using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class FirstAdminFromEnvironmentTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly ControlDatabase _database;
    private readonly AccountStore _accounts;

    public FirstAdminFromEnvironmentTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _accounts = new AccountStore(_database, _time, _meter, 1_000);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void The_variables_are_the_two_the_plan_names()
    {
        Assert.Equal("BULLSEYE_ADMIN_USER", FirstAdminFromEnvironment.UserVariable);
        Assert.Equal("BULLSEYE_ADMIN_PASSWORD", FirstAdminFromEnvironment.PasswordVariable);
    }

    [Fact]
    public void With_both_variables_and_no_account_the_admin_is_made_and_a_later_start_changes_nothing()
    {
        FirstAdminResult first = FirstAdminFromEnvironment.Apply(_accounts, " admin ", "a-password-of-the-install");

        Assert.Equal(FirstAdminOutcome.Created, first.Outcome);
        Assert.Equal(("admin", Role.Admin), (first.User!.Name, first.User.Role));
        Assert.Empty(first.Problems);
        Assert.Equal(first.User, _accounts.Verify("admin", "a-password-of-the-install"));

        FirstAdminResult again = FirstAdminFromEnvironment.Apply(_accounts, "admin", "another-password-now");

        Assert.Equal(FirstAdminOutcome.AccountExists, again.Outcome);
        Assert.Null(_accounts.Verify("admin", "another-password-now"));
        Assert.NotNull(_accounts.Verify("admin", "a-password-of-the-install"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", "")]
    [InlineData("admin", null)]
    [InlineData("admin", "")]
    public void Without_a_password_nothing_is_made_and_setup_stays_open_as_with_the_env_file_as_shipped(string? user, string? password)
    {
        FirstAdminResult result = FirstAdminFromEnvironment.Apply(_accounts, user, password);

        Assert.Equal(FirstAdminOutcome.NotAsked, result.Outcome);
        Assert.Empty(result.Problems);
        Assert.False(_accounts.AnyUser());
    }

    [Theory]
    [InlineData(null, "a-password-of-the-install", "BULLSEYE_ADMIN_USER")]
    [InlineData("  ", "a-password-of-the-install", "BULLSEYE_ADMIN_USER")]
    [InlineData("admin", "too-short", "BULLSEYE_ADMIN_PASSWORD")]
    [InlineData("ad\tmin", "a-password-of-the-install", "BULLSEYE_ADMIN_USER")]
    public void Values_outside_the_rules_make_nobody_and_the_problem_names_the_variable_and_never_the_value(string? user, string? password, string variable)
    {
        FirstAdminResult result = FirstAdminFromEnvironment.Apply(_accounts, user, password);

        Assert.Equal(FirstAdminOutcome.Refused, result.Outcome);
        Assert.Null(result.User);
        string problem = Assert.Single(result.Problems);
        Assert.Contains(variable, problem, StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(password))
        {
            Assert.DoesNotContain(password, problem, StringComparison.Ordinal);
            Assert.DoesNotContain(password, result.ToString(), StringComparison.Ordinal);
        }

        Assert.False(_accounts.AnyUser());
    }
}
