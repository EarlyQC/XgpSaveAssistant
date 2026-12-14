using System.Net;
using System.Text.RegularExpressions;

namespace XgpSaveAssistant.App;

internal static class ReleaseNotes
{
	// Keep the update UI responsive even if a feed returns a very large document.
	private const int MaxLength = 64 * 1024;

	public static string? FromGitHubPage(string page)
	{
		const string marker = "data-test-selector=\"body-content\"";
		var start = page.IndexOf(marker, StringComparison.Ordinal);
		if (start < 0) return null;
		start = page.IndexOf('>', start + marker.Length);
		if (start < 0) return null;
		var end = page.IndexOf("</div>", ++start, StringComparison.OrdinalIgnoreCase);
		if (end < 0) return null;

		// Text only: do not load links, images or markup from a release into the UI.
		var body = page.Substring(start, Math.Min(MaxLength, end - start));
		body = Regex.Replace(body, @"<li\b[^>]*>", "\n• ", RegexOptions.IgnoreCase);
		body = Regex.Replace(body, @"<(?:br|/p|/h[1-6]|/li)\b[^>]*>", "\n", RegexOptions.IgnoreCase);
		return WebUtility.HtmlDecode(Regex.Replace(body, @"<[^<>]*>", ""));
	}

	public static string? ForDisplay(string? notes)
	{
		if (string.IsNullOrWhiteSpace(notes)) return null;
		var lines = new List<string>();
		foreach (var raw in notes[..Math.Min(MaxLength, notes.Length)].ReplaceLineEndings("\n").Split('\n'))
		{
			var line = raw.Trim().TrimStart('#').Trim();
			if (line.Length == 0) continue;
			// Release packages also include installation instructions and checksums.
			if (Regex.IsMatch(line, @"^(安装或升级|安装说明|Installation|Downloads?|SHA-?256|Checksums?)[:：]?$",
				RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) break;
			if (line.StartsWith("- ") || line.StartsWith("* ") || line.StartsWith("+ "))
				line = "• " + line[2..];
			line = Regex.Replace(line, @"\[([^\[\]\n]+)\]\([^()\n]*\)", "$1");
			lines.Add(line.Replace("**", "").Replace("`", ""));
		}
		return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
	}
}
