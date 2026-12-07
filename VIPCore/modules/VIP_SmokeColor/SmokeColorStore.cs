using MySqlConnector;

namespace VIP_SmokeColor;

internal sealed class SmokeColorStore(string connectionString)
{
    private readonly SemaphoreSlim _schemaLock = new(1);
    private volatile bool _schemaReady;

    public async Task<int?> LoadAsync(ulong steamId)
    {
        await using var db = new MySqlConnection(connectionString);
        await db.OpenAsync().ConfigureAwait(false);
        await EnsureTableAsync(db).ConfigureAwait(false);

        await using var command = db.CreateCommand();
        command.CommandText = "SELECT color FROM vip_smoke_colors WHERE steamid64 = @steamId";
        command.Parameters.AddWithValue("@steamId", steamId);
        var value = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return value is int color and >= -2 and <= 0xFFFFFF ? color : null;
    }

    public async Task SaveAsync(ulong steamId, int color)
    {
        await using var db = new MySqlConnection(connectionString);
        await db.OpenAsync().ConfigureAwait(false);
        await EnsureTableAsync(db).ConfigureAwait(false);

        await using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO vip_smoke_colors (steamid64, color) VALUES (@steamId, @color)
            ON DUPLICATE KEY UPDATE color = @color
            """;
        command.Parameters.AddWithValue("@steamId", steamId);
        command.Parameters.AddWithValue("@color", color);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private async Task EnsureTableAsync(MySqlConnection db)
    {
        if (_schemaReady) return;

        await _schemaLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_schemaReady) return;

            await using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS vip_smoke_colors (
                    steamid64 BIGINT UNSIGNED NOT NULL PRIMARY KEY,
                    color INT NOT NULL
                ) ENGINE=InnoDB
                """;
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }
}
