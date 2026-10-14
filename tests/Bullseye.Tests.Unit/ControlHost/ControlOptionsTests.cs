using Bullseye.Control.Host.Hosting;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

public class ControlOptionsTests
{
    private static ControlOptions From(params (string Name, string Value)[] variables)
    {
        var all = variables.ToDictionary(variable => variable.Name, variable => variable.Value, StringComparer.Ordinal);
        return ControlOptions.FromEnvironment(name => all.GetValueOrDefault(name));
    }

    [Fact]
    public void Without_variables_the_defaults_hold()
    {
        ControlOptions options = From();

        Assert.Equal("/data", options.DataDirectory);
        Assert.Equal(Path.Combine("/data", "keys"), options.Keys);
        Assert.Equal("/app/web", options.WebRoot);
        Assert.Equal(new Uri("https://127.0.0.1:7443"), options.MediaCoreAddress);
        Assert.Null(options.AdminUser);
        Assert.Null(options.AdminPassword);
        Assert.Equal(LogLevel.Information, options.LogLevel);
        Assert.False(options.ExposeOpenApi);
    }

    [Fact]
    public void Every_variable_is_read_and_an_empty_one_is_unset()
    {
        ControlOptions options = From(
            ("BULLSEYE_DATA", "/srv/data"),
            ("BULLSEYE_KEY_DIR", "/srv/keys"),
            ("BULLSEYE_WEB_ROOT", "/srv/web"),
            ("BULLSEYE_MEDIA_URL", "https://127.0.0.1:9443"),
            ("BULLSEYE_ADMIN_USER", "admin"),
            ("BULLSEYE_ADMIN_PASSWORD", ""),
            ("BULLSEYE_LOG_LEVEL", "debug"),
            ("BULLSEYE_OPENAPI", "1"));

        Assert.Equal(("/srv/data", "/srv/keys", "/srv/web"), (options.DataDirectory, options.Keys, options.WebRoot));
        Assert.Equal(new Uri("https://127.0.0.1:9443"), options.MediaCoreAddress);
        Assert.Equal(("admin", (string?)null), (options.AdminUser, options.AdminPassword));
        Assert.Equal(LogLevel.Debug, options.LogLevel);
        Assert.True(options.ExposeOpenApi);
    }

    [Theory]
    [InlineData("BULLSEYE_LOG_LEVEL", "loud")]
    [InlineData("BULLSEYE_LOG_LEVEL", "42")]
    [InlineData("BULLSEYE_MEDIA_URL", "not an address")]
    [InlineData("BULLSEYE_MEDIA_URL", "/relative")]
    [InlineData("BULLSEYE_OPENAPI", "yes")]
    public void A_value_that_cannot_be_used_stops_the_start_and_names_the_variable(string name, string value)
    {
        ControlStartException refused = Assert.Throws<ControlStartException>(() => From((name, value)));

        Assert.Contains(name, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_options_print_without_the_password()
    {
        ControlOptions options = From(("BULLSEYE_ADMIN_USER", "admin"), ("BULLSEYE_ADMIN_PASSWORD", "a-printed-password"));

        Assert.DoesNotContain("a-printed-password", options.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("a-printed-password", $"{options}", StringComparison.Ordinal);
    }
}
