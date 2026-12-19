// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace CrestronHomeDevTools;

internal static class DriverNotices
	{
	private const string Name = "THIRD-PARTY-NOTICES.txt";
	private const string Header = "Driver license documents: ";

	// Offline structural preflight. The build verifies the exact reviewed text against the inventory.
	internal static bool Present (ZipArchive archive)
		{
		var entries = archive.Entries.Where (e => e.FullName.Equals (Name, StringComparison.OrdinalIgnoreCase)).ToArray ();
		if (entries.Length != 1 || entries[0].FullName != Name || entries[0].Length is <= 0 or > 16 * 1024 * 1024)
			return false;
		using var input = entries[0].Open ();
		var data = new byte[(int)entries[0].Length];
		if (input.ReadAtLeast (data, data.Length, false) != data.Length || input.ReadByte () != -1)
			return false;
		string text;
		try { text = new UTF8Encoding (false, true).GetString (data).TrimStart ('\uFEFF').ReplaceLineEndings ("\n"); }
		catch (DecoderFallbackException) { return false; }
		if (text.Contains ('\0')) return false;
		// In generated notices a dependency's license cannot substitute for the driver's own documents.
		if (text.StartsWith ("Driver and third-party notices", StringComparison.Ordinal))
			{
			var sections = text.Split ("\n" + new string ('=', 72) + "\n", StringSplitOptions.None);
			var header = sections[0].Split ('\n').FirstOrDefault (line => line.StartsWith (Header, StringComparison.Ordinal));
			if (header == null) return false;
			var required = header[Header.Length..].Split (", ").ToHashSet (StringComparer.Ordinal);
			var driver = new StringBuilder ();
			foreach (var section in sections.Skip (1))
				{
				var fields = section.Split ('\n', 3);
				if (fields.Length == 3 && required.Remove (fields[0])) driver.AppendLine (fields[2]);
				}
			if (required.Count != 0) return false;
			text = driver.ToString ();
			}
		return Regex.IsMatch (text, @"(?im)^[ \t]*(?:copyright\b|©)[^\n]*\p{L}{2}", RegexOptions.NonBacktracking) &&
			Regex.IsMatch (text, @"(?i)\b(?:permission is hereby granted|redistribution and use|licensed under|license grant|grant of copyright license|permission to use|you may (?:copy|use|redistribute))\b", RegexOptions.NonBacktracking);
		}
	}
