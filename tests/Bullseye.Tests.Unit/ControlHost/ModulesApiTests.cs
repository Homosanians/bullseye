using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public class ModulesApiTests
{
    // Routes in the plates module's API section, standing in for the module's own until it has them.
    private static void PlatesRoutes(WebApplication app)
    {
        app.MapGet("api/v1/plates/probe", () => Results.Ok()).RequireAccess(AccessAction.UseApp);
        app.MapPost("api/v1/plates/probe", () => Results.Ok()).RequireAccess(AccessAction.UseApp);
        app.MapDelete("api/v1/plates/probe", () => Results.Ok()).RequireAccess(AccessAction.UseApp);
        app.MapDelete("api/v1/plates/data", () => Results.NoContent()).RequireAccess(AccessAction.UseApp).AnswersWhileModuleOff();
        app.MapPost("api/v1/platesx/probe", () => Results.Ok()).RequireAccess(AccessAction.UseApp);
        app.MapPost("api/v1/plates/admin", () => Results.Ok()).RequireAccess(AccessAction.ChangeSystemSettings);
        app.MapPost("api/v1/plates/cameras/{id}", () => Results.Ok()).RequireCameraAccess(AccessAction.EditCamera);
    }

    private static Task<ControlHostFixture> Start() => ControlHostFixture.StartAsync(null, withAdmin: true, https: false, routes: PlatesRoutes);

    [Fact]
    public async Task Writes_to_a_module_that_is_off_answer_409_module_off()
    {
        await using ControlHostFixture host = await Start();
        MediaLinkTests.AddCamera(host, "drive");
        await host.SignInAsync();

        using HttpResponseMessage posted = await host.Client.PostAsync("api/v1/plates/probe", null);
        using HttpResponseMessage deleted = await host.Client.DeleteAsync("api/v1/plates/probe");

        Assert.Equal(HttpStatusCode.Conflict, posted.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
        JsonElement problem = await posted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(Problems.ModuleOff, problem.GetProperty("type").GetString());
        Assert.Equal("plates", problem.GetProperty("module").GetString());

        // A section that only begins with the same letters is not the module's.
        using HttpResponseMessage other = await host.Client.PostAsync("api/v1/platesx/probe", null);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);

        // Switched on for one camera, the module takes writes.
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("drive", new SettingsLayer { Plates = true });
        using HttpResponseMessage on = await host.Client.PostAsync("api/v1/plates/probe", null);
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
    }

    [Fact]
    public async Task Reads_and_the_delete_all_route_answer_while_off()
    {
        await using ControlHostFixture host = await Start();
        await host.SignInAsync();

        using HttpResponseMessage read = await host.Client.GetAsync("api/v1/plates/probe");
        using HttpResponseMessage deleteAll = await host.Client.DeleteAsync("api/v1/plates/data");

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleteAll.StatusCode);
    }

    [Fact]
    public async Task A_write_with_no_session_is_401_before_the_module_is_asked()
    {
        await using ControlHostFixture host = await Start();
        HttpClient nobody = host.NewBrowser(IPAddress.Parse("192.0.2.63"));

        using HttpResponseMessage posted = await nobody.PostAsync("api/v1/plates/probe", null);

        Assert.Equal(HttpStatusCode.Unauthorized, posted.StatusCode);
    }

    [Fact]
    public async Task A_user_without_the_routes_permission_is_refused_403_before_the_module_is_asked()
    {
        await using ControlHostFixture host = await Start();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "drive");
        await host.SignInAsync();
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.65"));
        await ScopedUser.ViewOnly("vera", "gate").SignInAsync(host, viewer);

        using HttpResponseMessage viewerWrite = await viewer.PostAsync("api/v1/plates/admin", null);
        using HttpResponseMessage viewerCamera = await viewer.PostAsync("api/v1/plates/cameras/gate", null);
        using HttpResponseMessage viewerHidden = await viewer.PostAsync("api/v1/plates/cameras/drive", null);
        using HttpResponseMessage adminWrite = await host.Client.PostAsync("api/v1/plates/admin", null);
        using HttpResponseMessage adminCamera = await host.Client.PostAsync("api/v1/plates/cameras/gate", null);

        Assert.Equal(HttpStatusCode.Forbidden, viewerWrite.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewerCamera.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, viewerHidden.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, adminWrite.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, adminCamera.StatusCode);
    }

    [Fact]
    public async Task Every_module_is_licensed_today()
    {
        await using ControlHostFixture host = await Start();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "drive");
        await host.SignInAsync();

        JsonElement modules = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/modules");

        Assert.NotEqual(0, modules.GetArrayLength());
        Assert.All(modules.EnumerateArray(), module => Assert.True(module.GetProperty("licensed").GetBoolean()));
        JsonElement plates = modules.EnumerateArray().Single(module => module.GetProperty("id").GetString() == "plates");
        Assert.False(plates.GetProperty("on").GetBoolean());
        Assert.Equal("off", plates.GetProperty("state").GetString());
        Assert.Equal(SettingPaths.Plates, plates.GetProperty("switch").GetString());
        Assert.Equal(JsonValueKind.Null, plates.GetProperty("worker").ValueKind);
    }

    [Fact]
    public async Task Every_signed_in_user_reads_the_modules_and_sees_only_their_own_cameras()
    {
        await using ControlHostFixture host = await Start();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "drive");
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveCamera("gate", new SettingsLayer { Plates = true });
        settings.SaveCamera("drive", new SettingsLayer { Plates = true });
        await host.SignInAsync();
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.64"));
        await ScopedUser.ViewOnly("vera", "gate").SignInAsync(host, viewer);

        JsonElement asAdmin = Plates(await host.Client.GetFromJsonAsync<JsonElement>("api/v1/modules"));
        JsonElement asViewer = Plates(await viewer.GetFromJsonAsync<JsonElement>("api/v1/modules"));

        Assert.True(asAdmin.GetProperty("on").GetBoolean());
        Assert.Equal("on", asAdmin.GetProperty("state").GetString());
        Assert.Equal(["drive", "gate"], asAdmin.GetProperty("onCameras").EnumerateArray().Select(id => id.GetString()!).Order(StringComparer.Ordinal));
        Assert.Equal(["gate"], asViewer.GetProperty("onCameras").EnumerateArray().Select(id => id.GetString()!));
    }

    [Fact]
    public async Task The_modules_list_says_where_each_modules_settings_are_drawn_and_what_the_modules_page_shows()
    {
        await using ControlHostFixture host = await Start();
        await host.SignInAsync();

        JsonElement plates = Plates(await host.Client.GetFromJsonAsync<JsonElement>("api/v1/modules"));

        Assert.Equal(["intelligence", "camera.detection"], plates.GetProperty("contributes").GetProperty("settings").EnumerateArray().Select(entry => entry.GetProperty("target").GetString()!));
        Assert.Equal(["global", "camera"], plates.GetProperty("switchScopes").EnumerateArray().Select(scope => scope.GetString()!));
        Assert.Equal("free", plates.GetProperty("licenceKind").GetString());
        Assert.Equal("sensitive", plates.GetProperty("permissions")[0].GetProperty("level").GetString());
        Assert.Equal(9, plates.GetProperty("tables").GetArrayLength());
    }

    [Fact]
    public async Task An_admin_deletes_a_modules_data_only_while_it_is_off_and_only_its_own_rows()
    {
        await using ControlHostFixture host = await Start();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SignInAsync();
        ControlDatabase control = host.Services.GetRequiredService<ControlDatabase>();
        Sql(control, "INSERT INTO lists (id, module, name, created_ms) VALUES ('a', 'plates', 'Banned', 1), ('b', 'faces', 'Family', 1);");

        using HttpResponseMessage unconfirmed = await host.Client.DeleteAsync("api/v1/modules/plates/data");
        using HttpResponseMessage unknown = await host.Client.DeleteAsync("api/v1/modules/nothing/data?confirm=nothing");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        using HttpResponseMessage whileOn = await host.Client.DeleteAsync("api/v1/modules/plates/data?confirm=plates");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = false });
        using HttpResponseMessage whileOff = await host.Client.DeleteAsync("api/v1/modules/plates/data?confirm=plates");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, unconfirmed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, whileOn.StatusCode);
        Assert.Equal(Problems.ModuleOn, (await whileOn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.NoContent, whileOff.StatusCode);
        string left = control.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT group_concat(id) FROM lists";
            return (string)command.ExecuteScalar()!;
        });
        Assert.Equal("b", left);
        Assert.True(host.Services.GetRequiredService<SettingsStore>().Snapshot().Cameras.ContainsKey("gate"));
    }

    [Fact]
    public async Task Deleting_a_modules_data_empties_every_table_of_1f_of_its_rows_and_keeps_the_other_modules_and_the_cores()
    {
        await using ControlHostFixture host = await Start();
        await host.SignInAsync();
        ControlDatabase control = host.Services.GetRequiredService<ControlDatabase>();
        LogDatabase logs = host.Services.GetRequiredService<LogDatabase>();
        foreach (string module in new[] { "plates", "faces" })
        {
            string m = module[0..1];
            Sql(control, $"""
                INSERT INTO identities (id, module, kind, created_ms, created_by, updated_ms) VALUES ('{m}i', '{module}', 'plate', 1, 'admin', 1);
                INSERT INTO identity_members (id, identity_id, module, member_kind, value, created_ms) VALUES ('{m}m', '{m}i', '{module}', 'plate_text', 'X', 1);
                INSERT INTO lists (id, module, name, created_ms) VALUES ('{m}l', '{module}', 'List', 1);
                INSERT INTO list_members (list_id, identity_id, module, added_ms, added_by) VALUES ('{m}l', '{m}i', '{module}', 1, 'admin');
                INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms) VALUES ('{m}l', '{m}i', 'gate', '{module}', 1);
                INSERT INTO reindex_runs (id, camera_id, module, from_ms, to_ms, model_version, state, requested_by, requested_ms) VALUES ('{m}r', 'gate', '{module}', 1, 2, 'v1', 'queued', 'admin', 1);
                """);
            LogSql(logs, $"""
                INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, created_ms) VALUES ('{m}e', 'o', '{module}', 'plate', 'recorded', 'ocr', 'v1', '[]', 1);
                INSERT INTO tier2_jobs (id, object_id, camera_id, module, klass, from_ms, to_ms, state, enqueued_ms) VALUES ('{m}j', 'o', 'gate', '{module}', 'alert', 1, 2, 'queued', 1);
                INSERT INTO tier2_usage (hour_ms, camera_id, module, accelerator_s, wall_s) VALUES (0, 'gate', '{module}', 1, 1);
                """);
        }

        Sql(control, "INSERT INTO camera_stream_offsets (camera_id, offset_ms, measured_ms) VALUES ('gate', 40, 1);");

        using HttpResponseMessage deleted = await host.Client.DeleteAsync("api/v1/modules/plates/data?confirm=plates");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        string[] controlTables = ["identities", "identity_members", "lists", "list_members", "list_cooldowns", "reindex_runs"];
        string[] logTables = ["enrichments", "tier2_jobs", "tier2_usage"];
        Assert.All(controlTables, table => Assert.Equal("faces", ModulesIn(control.Connect(), table)));
        Assert.All(logTables, table => Assert.Equal("faces", ModulesIn(logs.Connect(), table)));
        Assert.Equal(1, Rows(control, "camera_stream_offsets"));

        // Every table of the 1f migrations that has a module column is one the manifests name, so the delete above covers it.
        IReadOnlySet<(string, string)> shared = Bullseye.Control.Domain.Modules.ModuleTableRules.Shared;
        Assert.All(controlTables, table => Assert.Contains(("control", table), shared));
        Assert.All(logTables, table => Assert.Contains(("logs", table), shared));
    }

    private static string ModulesIn(Microsoft.Data.Sqlite.SqliteConnection connection, string table)
    {
        using (connection)
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // A test's own table name.
            command.CommandText = $"SELECT group_concat(DISTINCT module) FROM {table}";
#pragma warning restore CA2100
            return command.ExecuteScalar()?.ToString() ?? string.Empty;
        }
    }

    private static void LogSql(LogDatabase logs, string sql) => logs.Write((connection, transaction) =>
    {
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // A test's own statements.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteNonQuery();
    });

    [Fact]
    public async Task With_one_broken_manifest_the_host_starts_the_good_module_works_and_the_broken_one_is_listed_as_failed()
    {
        System.Text.Json.Nodes.JsonObject broken = Bullseye.Tests.Unit.Control.ModuleManifestTests.Plates();
        broken["id"] = "demo";
        broken["name"] = "Demo";
        broken["switch"]!["setting"] = SettingPaths.FaceRecognition;
        broken["settings"] = new System.Text.Json.Nodes.JsonArray(SettingPaths.FaceRecognition);
        broken["api"]!["prefix"] = "/api/v1/demo";
        broken["contributes"] = System.Text.Json.Nodes.JsonNode.Parse("""{ "settings": [{ "target": "nowhere", "title": "Demo", "order": 1, "rows": ["analysis.face_recognition"] }] }""");
        var registry = new ModuleRegistry(
            [("demo.json", broken.ToJsonString()), ("plates.json", Bullseye.Tests.Unit.Control.ModuleManifestTests.Plates().ToJsonString())],
            ManifestSchema.Builtin());
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(
            services => services.AddSingleton(registry), withAdmin: true, https: false, routes: app =>
            {
                PlatesRoutes(app);
                app.MapPost("api/v1/demo/probe", () => Results.Ok()).RequireAccess(AccessAction.UseApp);
            });
        MediaLinkTests.AddCamera(host, "gate");
        await host.SignInAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true, FaceRecognition = true });

        JsonElement modules = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/modules");
        using HttpResponseMessage platesWrite = await host.Client.PostAsync("api/v1/plates/probe", null);
        using HttpResponseMessage demoWrite = await host.Client.PostAsync("api/v1/demo/probe", null);

        JsonElement demo = modules.EnumerateArray().Single(module => module.GetProperty("id").GetString() == "demo");
        Assert.Equal("failed", demo.GetProperty("state").GetString());
        Assert.False(demo.GetProperty("on").GetBoolean());
        Assert.Contains("nowhere", demo.GetProperty("problems")[0].GetString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, demo.GetProperty("switch").GetString());
        Assert.Equal("on", Plates(modules).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.OK, platesWrite.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, demoWrite.StatusCode);
    }

    private static int Rows(ControlDatabase control, string table) => control.Write((connection, transaction) =>
    {
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // A test's own table name.
        command.CommandText = $"SELECT count(*) FROM {table}";
#pragma warning restore CA2100
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    });

    private static void Sql(ControlDatabase control, string sql) => control.Write((connection, transaction) =>
    {
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // A test's own statements.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteNonQuery();
    });

    [Fact]
    public async Task A_manifest_that_lost_a_clash_cannot_delete_the_winners_data()
    {
        // zz.json says it is plates too: it fails, listed as zz, and deleting by it would take plates' rows.
        var registry = new ModuleRegistry(
            [("plates.json", Bullseye.Tests.Unit.Control.ModuleManifestTests.Plates().ToJsonString()),
             ("zz.json", Bullseye.Tests.Unit.Control.ModuleManifestTests.Plates().ToJsonString())],
            ManifestSchema.Builtin());
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(
            services => services.AddSingleton(registry), withAdmin: true, https: false, routes: PlatesRoutes);
        await host.SignInAsync();
        ControlDatabase control = host.Services.GetRequiredService<ControlDatabase>();
        Sql(control, "INSERT INTO lists (id, module, name, created_ms) VALUES ('a', 'plates', 'Banned', 1);");

        using HttpResponseMessage refused = await host.Client.DeleteAsync("api/v1/modules/zz/data?confirm=zz");

        Assert.Equal("zz", Assert.Single(registry.Failed).Id);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(Problems.ModuleDataShared, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        Assert.Equal(1, Rows(control, "lists"));
    }

    [Fact]
    public async Task A_database_whose_delete_fails_keeps_all_its_rows_and_the_attempt_is_audited()
    {
        await using ControlHostFixture host = await Start();
        await AuditHooksTests.StartAuditAsync(host);
        await host.SignInAsync();
        ControlDatabase control = host.Services.GetRequiredService<ControlDatabase>();
        Sql(control, """
            INSERT INTO identities (id, module, kind, created_ms, created_by, updated_ms) VALUES ('i', 'plates', 'plate', 1, 'admin', 1);
            INSERT INTO lists (id, module, name, created_ms) VALUES ('a', 'plates', 'Banned', 1);
            INSERT INTO list_members (list_id, identity_id, module, added_ms, added_by) VALUES ('a', 'i', 'plates', 1, 'admin');
            INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms) VALUES ('a', 'i', 'gate', 'plates', 1);
            CREATE TRIGGER keep_members BEFORE DELETE ON list_members BEGIN SELECT RAISE(ABORT, 'kept'); END;
            """);

        using HttpResponseMessage failed = await host.Client.DeleteAsync("api/v1/modules/plates/data?confirm=plates");

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        // list_cooldowns went first, in the same transaction as list_members, so it is back; so is everything after.
        Assert.Equal(1, Rows(control, "list_cooldowns"));
        Assert.Equal(1, Rows(control, "lists"));
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(audit, entry => entry.Action == "module_data_deleted" && entry.Description.Contains("deleted part of the data", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_viewer_cannot_delete_a_modules_data()
    {
        await using ControlHostFixture host = await Start();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SignInAsync();
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.66"));
        await ScopedUser.ViewOnly("vera", "gate").SignInAsync(host, viewer);

        using HttpResponseMessage refused = await viewer.DeleteAsync("api/v1/modules/plates/data?confirm=plates");

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    private static JsonElement Plates(JsonElement modules) =>
        modules.EnumerateArray().Single(module => module.GetProperty("id").GetString() == "plates");
}
