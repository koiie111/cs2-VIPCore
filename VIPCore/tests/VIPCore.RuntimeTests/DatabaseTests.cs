using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using VIPCore;

internal static class DatabaseTests
{
    internal static async Task Run(VipCore core, int port)
    {
        var connectionString = $"Server=127.0.0.1;Port={port};Database=vipcore_runtime_tests;User ID=root;Default Command Timeout=8";
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        if (await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE()") != 0)
            throw new InvalidOperationException("Use an empty, disposable localhost database.");

        core.CoreConfig = new CoreConfig { ServerId = 17, ServerIp = "127.0.0.1", ServerPort = 29766, VipLogging = false };
        var database = new Database(core, NullLogger.Instance, connectionString);
        await database.CreateTable();
        var now = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await connection.ExecuteAsync("""
            INSERT INTO vip_users (account_id,sid,name,lastvisit,`group`,expires) VALUES
                (1,17,'test',0,'QA',@expired), (2,17,'test',0,'QA',@expired),
                (3,17,'test',0,'QA',0), (4,17,'test',0,'QA',@now),
                (5,18,'test',0,'QA',@expired), (6,17,'test',0,'QA',@expired);
            """, new { now, expired = now - 60 });

        var noExpiry = Enumerable.Range(100, 24).ToArray();
        await database.RemoveExpiredOnlineUsers(noExpiry, now);
        var before = await SelectCount(connection);
        Require((await database.RemoveExpiredOnlineUsers(noExpiry, now)).Count == 0, "Empty expiry result");
        var selects = await SelectCount(connection) - before;
        Require(selects == 2, "Two SELECTs for a 24-player pass");
        Console.WriteLine($"VIPCore MySQL SELECT count for 24 players: {selects}.");

        var removed = await database.RemoveExpiredOnlineUsers([1, 3, 4, 5], now);
        Require(removed.Select(user => user.account_id).SequenceEqual([1]), "Only expired online row for current server");
        Require(await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM vip_users") == 5,
            "Offline, permanent, equal-time and other server rows are untouched");
        Require(await database.GetActiveUser(1) is null && await database.GetActiveUser(3) is { expires: 0 },
            "Active lookup distinguishes absent and permanent VIP");

        var renewed = now + 3600;
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE vip_users SET expires = @renewed WHERE account_id = 6 AND sid = 17",
            new { renewed }, transaction);
        var cleanup = database.RemoveExpiredOnlineUsers([6], now);
        // Wait until cleanup attempts DELETE against the locked row before committing the renewal.
        await using var observer = new MySqlConnection(connectionString);
        await observer.OpenAsync();
        var deleteStarted = false;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            deleteStarted = await observer.ExecuteScalarAsync<int>("""
                SELECT COUNT(*) FROM information_schema.processlist
                WHERE db = DATABASE() AND info LIKE 'DELETE FROM vip_users WHERE account_id%'
                """) > 0;
            if (deleteStarted) break;
            await Task.Delay(20);
        }
        await transaction.CommitAsync();
        Require(deleteStarted && (await cleanup).Count == 0, "Conditional deletion preserves a concurrent renewal");
        await database.UpdatePlayerName(6, "updated");
        Require(await database.GetActiveUser(6) is { name: "updated" } user && user.expires == renewed,
            "Disconnect saves only the name");
        Console.WriteLine("VIPCore MySQL integration tests passed.");
    }

    private static async Task<long> SelectCount(MySqlConnection connection)
    {
        var row = await connection.QuerySingleAsync<(string Name, long Value)>("SHOW GLOBAL STATUS LIKE 'Com_select'");
        return row.Value;
    }

    private static void Require(bool expected, string scenario)
    {
        if (!expected) throw new InvalidOperationException(scenario);
    }
}
