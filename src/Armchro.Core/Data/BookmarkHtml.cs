using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Armchro.Core.Data;

/// <summary>Import and export of bookmarks in the Netscape HTML format used by Chrome, Edge and Firefox.</summary>
public static partial class BookmarkHtml
{
    public static string Export(BookmarkRepository repository)
    {
        var all = repository.GetAll();
        var children = all.Where(b => b.ParentId != null).GroupBy(b => b.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(b => b.Position).ThenBy(b => b.Id).ToList());

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE NETSCAPE-Bookmark-file-1>");
        sb.AppendLine("<!-- This is an automatically generated file. It will be read and overwritten. DO NOT EDIT! -->");
        sb.AppendLine("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">");
        sb.AppendLine("<TITLE>Bookmarks</TITLE>");
        sb.AppendLine("<H1>Bookmarks</H1>");
        sb.AppendLine("<DL><p>");
        foreach (var root in all.Where(b => b.ParentId == null).OrderBy(b => b.Position))
        {
            WriteFolder(sb, root, children, 1, root.Special == BookmarkRepository.BarRoot);
        }

        sb.AppendLine("</DL><p>");
        return sb.ToString();
    }

    private static void WriteFolder(StringBuilder sb, Bookmark folder, Dictionary<long, List<Bookmark>> children, int depth, bool toolbar)
    {
        var indent = new string(' ', depth * 4);
        sb.Append(indent).Append("<DT><H3 ADD_DATE=\"").Append(ToUnix(folder.Created)).Append('"');
        if (toolbar)
        {
            sb.Append(" PERSONAL_TOOLBAR_FOLDER=\"true\"");
        }

        sb.Append('>').Append(WebUtility.HtmlEncode(folder.Title)).AppendLine("</H3>");
        sb.Append(indent).AppendLine("<DL><p>");
        if (children.TryGetValue(folder.Id, out var items))
        {
            foreach (var item in items)
            {
                if (item.IsFolder)
                {
                    WriteFolder(sb, item, children, depth + 1, false);
                }
                else
                {
                    sb.Append(indent).Append("    <DT><A HREF=\"").Append(WebUtility.HtmlEncode(item.Url ?? string.Empty))
                      .Append("\" ADD_DATE=\"").Append(ToUnix(item.Created)).Append("\">")
                      .Append(WebUtility.HtmlEncode(item.Title)).AppendLine("</A>");
                }
            }
        }

        sb.Append(indent).AppendLine("</DL><p>");
    }

    /// <summary>Imports a bookmarks HTML file. Returns the number of bookmarks added.</summary>
    public static int Import(BookmarkRepository repository, string html, string importFolderTitle)
    {
        var importRoot = repository.AddFolder(repository.OtherFolderId, importFolderTitle);
        var stack = new Stack<long>();
        long? pendingFolder = null;
        var count = 0;
        var sawFirstList = false;

        foreach (Match m in TokenRegex().Matches(html))
        {
            if (m.Groups["folder"].Success)
            {
                var title = Clean(m.Groups["folder"].Value);
                var isToolbar = m.Groups["fattrs"].Value.Contains("PERSONAL_TOOLBAR_FOLDER", StringComparison.OrdinalIgnoreCase);
                var parent = stack.Count > 0 ? stack.Peek() : importRoot;
                pendingFolder = isToolbar ? repository.BarFolderId : repository.AddFolder(parent, string.IsNullOrEmpty(title) ? "Folder" : title);
            }
            else if (m.Groups["href"].Success)
            {
                var url = WebUtility.HtmlDecode(m.Groups["href"].Value).Trim();
                if (!IsImportableUrl(url))
                {
                    continue;
                }

                var title = Clean(m.Groups["title"].Value);
                var parent = stack.Count > 0 ? stack.Peek() : importRoot;
                repository.Add(parent, string.IsNullOrEmpty(title) ? url : title, url);
                count++;
            }
            else if (m.Value.StartsWith("</", StringComparison.Ordinal))
            {
                if (stack.Count > 0)
                {
                    stack.Pop();
                }
            }
            else
            {
                // <DL>: the first one is the document root; later ones open the pending folder.
                if (!sawFirstList)
                {
                    sawFirstList = true;
                    if (pendingFolder is null)
                    {
                        stack.Push(importRoot);
                        continue;
                    }
                }

                stack.Push(pendingFolder ?? (stack.Count > 0 ? stack.Peek() : importRoot));
                pendingFolder = null;
            }
        }

        repository.NotifyChanged();
        return count;
    }

    private static bool IsImportableUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && (uri.Scheme is "http" or "https" or "ftp" or "file");

    private static string Clean(string text) => WebUtility.HtmlDecode(TagRegex().Replace(text, string.Empty)).Trim();

    private static long ToUnix(DateTime time) => new DateTimeOffset(time).ToUnixTimeSeconds();

    [GeneratedRegex(@"<DT>\s*<H3(?<fattrs>[^>]*)>(?<folder>.*?)</H3>|<DT>\s*<A\s[^>]*?HREF=""(?<href>[^""]*)""[^>]*>(?<title>.*?)</A>|<DL>|</DL>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TokenRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();
}
