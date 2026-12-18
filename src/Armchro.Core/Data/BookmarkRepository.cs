using Microsoft.Data.Sqlite;

namespace Armchro.Core.Data;

public sealed class Bookmark
{
    public long Id { get; init; }

    public long? ParentId { get; init; }

    public bool IsFolder { get; init; }

    public string Title { get; init; } = string.Empty;

    public string? Url { get; init; }

    public int Position { get; init; }

    public DateTime Created { get; init; }

    /// <summary>"bar" or "other" for the two root folders.</summary>
    public string? Special { get; init; }
}

public sealed class BookmarkRepository
{
    public const string BarRoot = "bar";
    public const string OtherRoot = "other";

    private readonly ProfileDatabase _db;

    internal BookmarkRepository(ProfileDatabase db)
    {
        _db = db;
        EnsureRoots();
    }

    public event EventHandler? Changed;

    public long BarFolderId { get; private set; }

    public long OtherFolderId { get; private set; }

    private void EnsureRoots()
    {
        using var c = _db.Open();
        BarFolderId = EnsureRoot(c, BarRoot, "Bookmarks bar", 0);
        OtherFolderId = EnsureRoot(c, OtherRoot, "Other bookmarks", 1);
    }

    private static long EnsureRoot(SqliteConnection c, string special, string title, int position)
    {
        using (var find = c.Command("SELECT id FROM bookmarks WHERE special = $s", ("$s", special)))
        {
            if (find.ExecuteScalar() is long id)
            {
                return id;
            }
        }

        using var insert = c.Command("""
            INSERT INTO bookmarks (parent_id, is_folder, title, url, position, created, special)
            VALUES (NULL, 1, $title, NULL, $pos, $now, $s);
            SELECT last_insert_rowid();
            """, ("$title", title), ("$pos", position), ("$now", ProfileDatabase.Now()), ("$s", special));
        return (long)insert.ExecuteScalar()!;
    }

    public IReadOnlyList<Bookmark> GetChildren(long parentId)
    {
        using var c = _db.Open();
        using var cmd = c.Command(Select + " WHERE parent_id = $p ORDER BY position, id", ("$p", parentId));
        return Read(cmd);
    }

    public IReadOnlyList<Bookmark> GetAll()
    {
        using var c = _db.Open();
        using var cmd = c.Command(Select + " ORDER BY parent_id, position, id");
        return Read(cmd);
    }

    public Bookmark? Get(long id)
    {
        using var c = _db.Open();
        using var cmd = c.Command(Select + " WHERE id = $id", ("$id", id));
        return Read(cmd).FirstOrDefault();
    }

    public Bookmark? FindByUrl(string url)
    {
        using var c = _db.Open();
        using var cmd = c.Command(Select + " WHERE url = $url AND is_folder = 0 ORDER BY id LIMIT 1", ("$url", url));
        return Read(cmd).FirstOrDefault();
    }

    public IReadOnlyList<Bookmark> Search(string text, int limit = 200)
    {
        using var c = _db.Open();
        var q = "%" + HistoryRepository.EscapeLike(text.Trim()) + "%";
        using var cmd = c.Command(Select + """
             WHERE is_folder = 0 AND (title LIKE $q ESCAPE '\' OR url LIKE $q ESCAPE '\')
            ORDER BY title LIMIT $limit
            """, ("$q", q), ("$limit", limit));
        return Read(cmd);
    }

    public long Add(long parentId, string title, string url)
    {
        var id = Insert(parentId, false, title, url);
        Changed?.Invoke(this, EventArgs.Empty);
        return id;
    }

    public long AddFolder(long parentId, string title)
    {
        var id = Insert(parentId, true, title, null);
        Changed?.Invoke(this, EventArgs.Empty);
        return id;
    }

    private long Insert(long parentId, bool isFolder, string title, string? url)
    {
        url = Navigation.UrlPrivacy.StripCredentialsOrNull(url);
        title = Navigation.UrlPrivacy.RedactText(title ?? string.Empty);
        using var c = _db.Open();
        using var cmd = c.Command("""
            INSERT INTO bookmarks (parent_id, is_folder, title, url, position, created)
            VALUES ($p, $f, $title, $url, (SELECT COALESCE(MAX(position), -1) + 1 FROM bookmarks WHERE parent_id = $p), $now);
            SELECT last_insert_rowid();
            """, ("$p", parentId), ("$f", isFolder ? 1 : 0), ("$title", string.IsNullOrWhiteSpace(title) ? (url ?? "Untitled") : title.Trim()),
            ("$url", url), ("$now", ProfileDatabase.Now()));
        return (long)cmd.ExecuteScalar()!;
    }

    public void Update(long id, string title, string? url)
    {
        url = Navigation.UrlPrivacy.StripCredentialsOrNull(url);
        title = Navigation.UrlPrivacy.RedactText(title);
        using var c = _db.Open();
        using var cmd = c.Command("UPDATE bookmarks SET title = $title, url = CASE WHEN is_folder = 1 THEN NULL ELSE $url END WHERE id = $id AND special IS NULL",
            ("$title", title.Trim()), ("$url", url), ("$id", id));
        cmd.ExecuteNonQuery();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Moves an item into <paramref name="newParentId"/> at <paramref name="position"/> (-1 = end).</summary>
    public void Move(long id, long newParentId, int position = -1)
    {
        if (id == newParentId || IsDescendant(newParentId, id))
        {
            throw new InvalidOperationException("A folder cannot be moved into itself.");
        }

        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        var siblings = new List<long>();
        using (var cmd = c.Command("SELECT id FROM bookmarks WHERE parent_id = $p AND id <> $id ORDER BY position, id", ("$p", newParentId), ("$id", id)))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                siblings.Add(reader.GetInt64(0));
            }
        }

        if (position < 0 || position > siblings.Count)
        {
            position = siblings.Count;
        }

        siblings.Insert(position, id);
        for (var i = 0; i < siblings.Count; i++)
        {
            using var update = c.Command("UPDATE bookmarks SET parent_id = $p, position = $pos WHERE id = $id AND special IS NULL",
                ("$p", newParentId), ("$pos", i), ("$id", siblings[i]));
            update.ExecuteNonQuery();
        }

        tx.Commit();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Delete(long id)
    {
        using var c = _db.Open();
        using var cmd = c.Command("DELETE FROM bookmarks WHERE id = $id AND special IS NULL", ("$id", id));
        cmd.ExecuteNonQuery();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void DeleteByUrl(string url)
    {
        using var c = _db.Open();
        using var cmd = c.Command("DELETE FROM bookmarks WHERE url = $url AND is_folder = 0", ("$url", url));
        cmd.ExecuteNonQuery();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool IsDescendant(long candidate, long ancestor)
    {
        var current = Get(candidate);
        var guard = 0;
        while (current?.ParentId is long parent && guard++ < 1000)
        {
            if (parent == ancestor)
            {
                return true;
            }

            current = Get(parent);
        }

        return false;
    }

    /// <summary>Raises <see cref="Changed"/> after bulk operations done through other APIs (import).</summary>
    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private const string Select = "SELECT id, parent_id, is_folder, title, url, position, created, special FROM bookmarks";

    private static IReadOnlyList<Bookmark> Read(SqliteCommand cmd)
    {
        using var reader = cmd.ExecuteReader();
        var list = new List<Bookmark>();
        while (reader.Read())
        {
            list.Add(new Bookmark
            {
                Id = reader.GetInt64(0),
                ParentId = reader.GetNullableInt64(1),
                IsFolder = reader.GetInt64(2) != 0,
                Title = reader.GetString(3),
                Url = reader.GetNullableString(4),
                Position = reader.GetInt32(5),
                Created = ProfileDatabase.FromUnixMs(reader.GetInt64(6)),
                Special = reader.GetNullableString(7),
            });
        }

        return list;
    }
}
