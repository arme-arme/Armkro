namespace Armchro.Core.Data;

public enum SitePermissionState
{
    Ask = 0,
    Allow = 1,
    Block = 2,
}

public sealed record SitePermission(string Origin, string Kind, SitePermissionState State, DateTime Updated);

/// <summary>Remembered per-site permission decisions (camera, microphone, location, notifications, clipboard...).</summary>
public sealed class PermissionRepository
{
    private readonly ProfileDatabase _db;

    internal PermissionRepository(ProfileDatabase db) => _db = db;

    public event EventHandler? Changed;

    public SitePermissionState Get(string origin, string kind)
    {
        using var c = _db.Open();
        using var cmd = c.Command("SELECT state FROM permissions WHERE origin = $o AND kind = $k", ("$o", origin), ("$k", kind));
        return cmd.ExecuteScalar() is long state ? (SitePermissionState)state : SitePermissionState.Ask;
    }

    public void Set(string origin, string kind, SitePermissionState state)
    {
        using var c = _db.Open();
        if (state == SitePermissionState.Ask)
        {
            using var delete = c.Command("DELETE FROM permissions WHERE origin = $o AND kind = $k", ("$o", origin), ("$k", kind));
            delete.ExecuteNonQuery();
        }
        else
        {
            using var upsert = c.Command("""
                INSERT INTO permissions (origin, kind, state, updated) VALUES ($o, $k, $s, $t)
                ON CONFLICT(origin, kind) DO UPDATE SET state = $s, updated = $t
                """, ("$o", origin), ("$k", kind), ("$s", (int)state), ("$t", ProfileDatabase.Now()));
            upsert.ExecuteNonQuery();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<SitePermission> List()
    {
        using var c = _db.Open();
        using var cmd = c.Command("SELECT origin, kind, state, updated FROM permissions ORDER BY origin, kind");
        using var reader = cmd.ExecuteReader();
        var list = new List<SitePermission>();
        while (reader.Read())
        {
            list.Add(new SitePermission(reader.GetString(0), reader.GetString(1), (SitePermissionState)reader.GetInt32(2),
                ProfileDatabase.FromUnixMs(reader.GetInt64(3))));
        }

        return list;
    }

    public IReadOnlyList<SitePermission> ForOrigin(string origin) => List().Where(p => p.Origin == origin).ToList();

    public void ClearOrigin(string origin)
    {
        using var c = _db.Open();
        using var cmd = c.Command("DELETE FROM permissions WHERE origin = $o", ("$o", origin));
        cmd.ExecuteNonQuery();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ClearAll()
    {
        using var c = _db.Open();
        ProfileDatabase.Execute(c, "DELETE FROM permissions;");
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
