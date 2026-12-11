using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using ILogger = Microsoft.Extensions.Logging.ILogger;

namespace VIPCore;

public class Database(VipCore vipCore, ILogger logger, string dbConnectionString)
{
    // Register the request before dispatching it. Task.Run alone can reorder a grant,
    // a revoke and the next login. Other accounts must not wait for this account's SQL.
    private readonly Dictionary<int, Task> _pending = new();

    private Task<T> RunForAccount<T>(int accountId, Func<Task<T>> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (_pending)
        {
            previous = _pending.GetValueOrDefault(accountId, Task.CompletedTask);
            _pending[accountId] = completed.Task;
        }

        return Task.Run(async () =>
        {
            try
            {
                await previous;
                return await action();
            }
            finally
            {
                lock (_pending)
                {
                    if (_pending[accountId] == completed.Task) _pending.Remove(accountId);
                }
                completed.SetResult();
            }
        });
    }

    private Task RunForAccount(int accountId, Func<Task> action) =>
        RunForAccount(accountId, async () =>
        {
            await action();
            return true;
        });

    public async Task CreateTable()
    {
        try
        {
            await using var dbConnection = new MySqlConnection(dbConnectionString);
            await dbConnection.OpenAsync();

            const string createVipUsersTable = """
                                               CREATE TABLE IF NOT EXISTS `vip_users` (
                                                   `account_id` BIGINT NOT NULL,
                                                   `name` VARCHAR(64) NOT NULL,
                                                   `lastvisit` BIGINT NOT NULL,
                                                   `sid` BIGINT NOT NULL,
                                                   `group` VARCHAR(64) NOT NULL,
                                                   `expires` BIGINT NOT NULL,
                                               PRIMARY KEY (`account_id`, `sid`));
                                               """;


            await dbConnection.ExecuteAsync(createVipUsersTable);

            const string createVipServersTable = """
                                                 CREATE TABLE IF NOT EXISTS `vip_servers` (
                                                     `serverId` BIGINT NOT NULL,
                                                     `serverIp` VARCHAR(45) NOT NULL,
                                                     `port` INT NOT NULL,
                                                     `created_at` TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
                                                     `updated_at` TIMESTAMP,
                                                     PRIMARY KEY (`serverId`)
                                                 );
                                                 """;

            await dbConnection.ExecuteAsync(createVipServersTable);

            // Check if the ServerIP and ServerPort already exist
            const string checkVipServerQuery = """
                                               SELECT COUNT(*)
                                               FROM `vip_servers`
                                               WHERE `serverIp` = @ServerIP AND `port` = @ServerPort;
                                               """;

            var serverExists = await dbConnection.ExecuteScalarAsync<int>(checkVipServerQuery, new
            {
                ServerIP = vipCore.CoreConfig.ServerIp,
                ServerPort = vipCore.CoreConfig.ServerPort
            });

            if (serverExists == 0)
            {
                // Insert ServerIP and ServerPort from config into vip_servers table
                const string insertVipServerQuery = """
                                                    INSERT INTO `vip_servers` (`serverId`, `serverIp`, `port`)
                                                    VALUES (@ServerId, @ServerIP, @ServerPort);
                                                    """;

                await dbConnection.ExecuteAsync(insertVipServerQuery, new
                {
                    ServerId = vipCore.CoreConfig.ServerId,
                    ServerIP = vipCore.CoreConfig.ServerIp,
                    ServerPort = vipCore.CoreConfig.ServerPort,
                });
            }
        }
        catch (Exception e)
        {
            logger.LogError(e.ToString());
        }
    }

    public async Task<User?> GetExistingUserFromDb(int accountId)
    {
        try
        {
            await using var connection = new MySqlConnection(dbConnectionString);
            await connection.OpenAsync();
            var serverId = await ResolveServerId(connection);

            var existingUser = await connection.QuerySingleOrDefaultAsync<User>(
                @"SELECT * FROM vip_users WHERE account_id = @AccId AND sid = @sid",
                new { AccId = accountId, sid = serverId });

            return existingUser ?? null;
        }
        catch (Exception e)
        {
            logger.LogError(e.ToString());
            return null;
        }
    }

    public Task AddUserToDb(User user) =>
        RunForAccount(user.account_id, () => AddUserToDbAsync(user));

    private async Task AddUserToDbAsync(User user)
    {
        try
        {
            await using var connection = new MySqlConnection(dbConnectionString);
            await connection.OpenAsync();
            var serverId = await ResolveServerId(connection);

            if (user.sid != serverId) return;
            var existingUser = await connection.QuerySingleOrDefaultAsync<User>(
                @"SELECT * FROM vip_users WHERE account_id = @AccId AND sid = @sid", new
                {
                    AccId = user.account_id,
                    sid = serverId
                });

            if (existingUser != null)
            {
                vipCore.PrintLogWarning("User already exists");
                return;
            }

            await connection.ExecuteAsync(@"
                INSERT INTO vip_users (account_id, name, lastvisit, sid, `group`, expires)
                VALUES (@account_id, @name, @lastvisit, @sid, @group, @expires);", user);

            vipCore.PrintLogInfo("Player '{name} [{accId}]' has been successfully added", user.name, user.account_id);
        }
        catch (Exception e)
        {
            logger.LogError(e.ToString());
        }
    }

    internal Task<bool> UpdateUserInDb(User user) =>
        RunForAccount(user.account_id, () => UpdateUserInDbAsync(user));

    private async Task<bool> UpdateUserInDbAsync(User user)
    {
        try
        {
            await using var connection = new MySqlConnection(dbConnectionString);
            await connection.OpenAsync();
            var serverId = await ResolveServerId(connection);
            if (serverId != user.sid) return false;
            var updated = await connection.ExecuteAsync("""
                UPDATE vip_users SET name = @name, lastvisit = @lastvisit, `group` = @group, expires = @expires
                WHERE account_id = @account_id AND sid = @sid
                """, user);
            if (updated == 0) return false;

            vipCore.PrintLogInfo("Player '{name} [{accId}]' has been successfully updated", user.name,
                user.account_id);
            return true;
        }
        catch (Exception e)
        {
            logger.LogError(e.ToString());
            return false;
        }
    }

    public Task UpdateUserVip(int accountId, string name = "", string group = "", int time = -1) =>
        RunForAccount(accountId, () => UpdateUserVipAsync(accountId, name, group, time));

    private async Task UpdateUserVipAsync(int accountId, string name, string group, int time)
    {
        try
        {
            await using var connection = new MySqlConnection(dbConnectionString);
            await connection.OpenAsync();
            var serverId = await ResolveServerId(connection);
            // A partial edit must not write back a stale expiry after an external renewal.
            int? expires = time < 0 ? null : time == 0 ? 0 : vipCore.CalculateEndTimeInSeconds(time);
            var updated = await connection.ExecuteAsync("""
                UPDATE vip_users
                SET name = COALESCE(@name, name), `group` = COALESCE(@group, `group`),
                    expires = COALESCE(@expires, expires)
                WHERE account_id = @accountId AND sid = @serverId
                """, new
            {
                accountId, serverId, expires,
                name = string.IsNullOrEmpty(name) ? null : name,
                group = string.IsNullOrEmpty(group) ? null : group
            });
            if (updated == 0)
                vipCore.PrintLogWarning("User with account ID '{accountId}' does not exist", accountId);
            else
                vipCore.PrintLogInfo("VIP information updated for account {accountId}", accountId);
        }
        catch (Exception e)
        {
            logger.LogError(e.ToString());
        }
    }

    public Task RemoveUserFromDb(int accId) =>
        RunForAccount(accId, () => RemoveUserFromDbAsync(accId));

    private async Task RemoveUserFromDbAsync(int accId)
    {
        try
        {
            await using var connection = new MySqlConnection(dbConnectionString);
            await connection.OpenAsync();
            var serverId = await ResolveServerId(connection);
            var deleted = await connection.ExecuteAsync(
                "DELETE FROM vip_users WHERE account_id = @accId AND sid = @serverId", new { accId, serverId });
            if (deleted > 0) vipCore.PrintLogInfo("Removed VIP for account {accId}", accId);
        }
        catch (Exception e)
        {
            logger.LogError(e.ToString());
        }
    }

    internal Task<User?> GetActiveUser(int accountId) =>
        RunForAccount(accountId, () => GetActiveUserAsync(accountId));

    private async Task<User?> GetActiveUserAsync(int accountId)
    {
        await using var connection = new MySqlConnection(dbConnectionString);
        await connection.OpenAsync();
        var serverId = await ResolveServerId(connection);
        return await connection.QuerySingleOrDefaultAsync<User>(
            "SELECT * FROM vip_users WHERE account_id = @accountId AND sid = @serverId AND (expires > @now OR expires = 0)",
            new { accountId, serverId, now = DateTime.UtcNow.GetUnixEpoch() });
    }

    internal Task UpdatePlayerName(int accountId, string name) =>
        RunForAccount(accountId, () => UpdatePlayerNameAsync(accountId, name));

    private async Task UpdatePlayerNameAsync(int accountId, string name)
    {
        try
        {
            await using var connection = new MySqlConnection(dbConnectionString);
            await connection.OpenAsync();
            var serverId = await ResolveServerId(connection);
            await connection.ExecuteAsync(
                "UPDATE vip_users SET name = @name WHERE account_id = @accountId AND sid = @serverId",
                new { accountId, serverId, name });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to save player name for VIP account {AccountId}", accountId);
        }
    }

    internal async Task<List<User>> RemoveExpiredOnlineUsers(int[] accountIds, int now)
    {
        var removed = new List<User>();
        if (accountIds.Length == 0) return removed;

        await using var connection = new MySqlConnection(dbConnectionString);
        await connection.OpenAsync();
        var serverId = await ResolveServerId(connection);
        var expired = await connection.QueryAsync<User>(
            "SELECT * FROM vip_users WHERE account_id IN @accountIds AND sid = @serverId AND expires > 0 AND expires < @now",
            new { accountIds, serverId, now });

        foreach (var user in expired)
        {
            try
            {
                // A concurrent renewal changes expires, so the delete will match no row.
                var deleted = await connection.ExecuteAsync(
                    "DELETE FROM vip_users WHERE account_id = @account_id AND sid = @sid AND expires = @expires",
                    new { user.account_id, user.sid, user.expires });
                if (deleted == 0) continue;

                removed.Add(user);
                vipCore.PrintLogInfo("User '{name} [{accId}]' has been removed due to expired VIP status.",
                    user.name, user.account_id);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to delete expired VIP account {AccountId}", user.account_id);
            }
        }

        return removed;
    }

    private async Task<long> ResolveServerId(IDbConnection connection)
    {
        var config = vipCore.CoreConfig;
        // Zero is a valid server ID. A missing or ambiguous endpoint must fail the operation.
        var id = await connection.QuerySingleAsync<long>(
            "SELECT serverId FROM vip_servers WHERE serverIp = @ServerIP AND port = @ServerPort",
            new { ServerIP = config.ServerIp, config.ServerPort });
        if (id != config.ServerId)
            throw new InvalidOperationException($"VIP server ID mismatch: expected {config.ServerId}, found {id}.");
        return id;
    }
}
