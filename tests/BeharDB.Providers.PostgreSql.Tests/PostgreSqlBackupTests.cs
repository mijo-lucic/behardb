using BeharDB.Providers.Abstractions;

namespace BeharDB.Providers.PostgreSql.Tests;

public class PostgreSqlBackupTests
{
    private static readonly ConnectionProfile Profile = new()
    {
        Name = "p", ProviderId = "postgresql", Host = "db.example", Port = 25060, Database = "orders", Username = "admin", Password = "secret",
    };

    [Theory]
    [InlineData("250; 2615 2200 SCHEMA - public pg_database_owner", true)]
    [InlineData("250; 2615 2200 SCHEMA - public", true)]
    [InlineData("251; 2615 16493 SCHEMA - micromap micromap", false)]
    [InlineData("6676; 0 0 COMMENT - SCHEMA public pg_database_owner", false)]
    [InlineData("252; 2615 18526 SCHEMA - public_archive micromap", false)]
    public void Public_schema_is_found_in_the_table_of_contents(string line, bool expected) =>
        Assert.Equal(expected, PostgreSqlBackup.IsPublicSchemaEntry(line));

    [Theory]
    [InlineData("micromap-dev", "postgres")]
    [InlineData("postgres", "template1")]
    public void Databases_are_deleted_and_created_from_another_one(string database, string maintenance) =>
        Assert.Equal(maintenance, PostgreSqlDatabases.MaintenanceDatabase(database));

    [Theory]
    [InlineData("pg_dump (PostgreSQL) 17.11", 17, "17.11")]
    [InlineData("pg_dump (PostgreSQL) 18beta1", 18, "18")]
    [InlineData("pg_dump (PostgreSQL) 9.6.24", 9, "9.6.24")]
    public void Tool_version_is_read_from_its_output(string output, int major, string text)
    {
        Assert.Equal((major, text), PostgreSqlBackup.ParseVersion(output));
    }

    [Fact]
    public void Password_goes_in_the_environment_and_never_on_the_command_line()
    {
        var args = PostgreSqlBackup.ConnectionArgs(Profile, "orders_copy");
        var env = PostgreSqlBackup.ToolEnvironment(Profile);

        Assert.Equal(
            ["--host", "db.example", "--port", "25060", "--username", "admin", "--no-password", "--dbname", "orders_copy"],
            args);
        Assert.DoesNotContain(args, a => a.Contains("secret"));
        Assert.Equal("secret", env["PGPASSWORD"]);
        Assert.False(env.ContainsKey("PGSSLMODE"));
    }

    [Fact]
    public void Ssl_mode_of_the_profile_is_passed_on()
    {
        var profile = Profile with { Options = new Dictionary<string, string> { ["SSL Mode"] = "VerifyFull" } };

        Assert.Equal("verify-full", PostgreSqlBackup.ToolEnvironment(profile)["PGSSLMODE"]);
    }

    [Fact]
    public void A_folder_without_pg_dump_has_no_tools()
    {
        Assert.Empty(PostgreSqlBackup.FindTools(Path.GetTempPath()));
    }

    [Fact]
    public async Task Missing_tools_folder_fails_before_connecting_with_a_clear_message()
    {
        var provider = new PostgreSqlProvider();
        var request = new RestoreRequest(typeof(PostgreSqlBackupTests).Assembly.Location, "x") { ToolsDirectory = @"C:\no\such\bin" };

        var ex = await Assert.ThrowsAsync<BackupException>(() => provider.RestoreAsync(Profile, request));

        Assert.Contains("pg_dump", ex.Message);
    }
}
