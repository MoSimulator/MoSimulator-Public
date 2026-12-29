using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RobotFramework;
using RobotFramework.Controllers.GamePieceSystem;
using RobotFramework.GamePieceSystem;
using UnityEditor;
using UnityEngine;

internal static class AnimationPointProperties
{
    private const string Start = "// <generated-animation-point-properties>";
    private const string End = "// </generated-animation-point-properties>";

    internal static void Schedule(MonoBehaviour source)
    {
        if (source is not StateCommandRobotBase || source is not IGamePieceGraphSource) return;
        EditorApplication.delayCall += () => WriteProperties(source);
    }

    private static void WriteProperties(MonoBehaviour source)
    {
        if (!source || EditorApplication.isPlayingOrWillChangePlaymode) return;
        var edits = AnimationPathGraph.FindEdits(source);
        if (!edits || !edits.paths.Any(path => path.points.Count > 0 || path.removedPointIds?.Count > 0)) return;

        try
        {
            var script = MonoScript.FromMonoBehaviour(source);
            string path = script ? AssetDatabase.GetAssetPath(script) : null;
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || script.GetClass() != source.GetType())
                throw new InvalidOperationException("The robot must have a C# script in Assets.");

            string original;
            Encoding encoding;
            using (var reader = new StreamReader(path, new UTF8Encoding(false, true)))
            {
                original = reader.ReadToEnd();
                encoding = reader.CurrentEncoding;
            }
            string updated = UpdateProperties(original, source.GetType().Name, edits.paths);
            if (updated == original) return;

            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, updated, encoding);
                if (File.ReadAllText(path) != original)
                    throw new IOException("The robot script changed while adding its point properties. Reopen Animation Edit Mode to retry.");
                File.Replace(temp, path, null);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            AssetDatabase.ImportAsset(path);
        }
        catch (Exception exception) when (exception is InvalidOperationException || exception is IOException ||
                                          exception is UnauthorizedAccessException || exception is DecoderFallbackException)
        {
            Debug.LogError($"Could not add animation point properties to {source.GetType().Name}. {exception.Message}", source);
        }
    }

    private static string UpdateProperties(string source, string className, IEnumerable<GamePiecePathEdits.Path> paths)
    {
        var classes = Regex.Matches(source,
            @"(?m)^([ \t]*)(?:(?:public|internal|private|protected|sealed|abstract|partial|new)\s+)*class\s+@?" +
            Regex.Escape(className) + @"\b[\s\w:.,<>?]*\{");
        if (classes.Count != 1)
            throw new InvalidOperationException($"Could not locate a unique declaration for {className}.");

        var declaration = classes[0];
        int classBody = declaration.Index + declaration.Length;
        string indent = declaration.Groups[1].Value + "    ";
        string newline = source.Contains("\r\n") ? "\r\n" : "\n";
        string start = indent + Start + newline;
        int section = source.IndexOf(start, classBody, StringComparison.Ordinal);
        int end = source.IndexOf(indent + End, classBody, StringComparison.Ordinal);
        if ((section < 0) != (end < 0) || section >= 0 &&
            (end <= section || !string.IsNullOrWhiteSpace(source.Substring(classBody, section - classBody))))
            throw new InvalidOperationException("The generated point property section is incomplete or has moved.");

        string existing = section < 0 ? "" : source.Substring(section + start.Length, end - section - start.Length);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            if (path.removedPointIds == null || string.IsNullOrWhiteSpace(path.name)) continue;
            foreach (string id in path.removedPointIds) removed.Add($" => {Lookup(path.name, id)}!;");
        }
        string remaining = string.Join(newline, existing.Split(new[] { newline }, StringSplitOptions.None)
            .Where(line =>
            {
                int lookup = line.IndexOf(" => GetAnimationPoint(", StringComparison.Ordinal);
                return lookup < 0 || !removed.Contains(line.Substring(lookup));
            }));
        var names = new HashSet<string>(Regex.Matches(source, @"\b\w+\b").Cast<Match>()
            .Select(match => match.Value), StringComparer.Ordinal);
        var lookups = new HashSet<string>(StringComparer.Ordinal);
        var added = new StringBuilder();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path.name)) continue;
            foreach (var point in path.points)
            {
                if (string.IsNullOrEmpty(point.id) || point.state == null) continue;
                string lookup = Lookup(path.name, point.id);
                if (remaining.Contains(lookup) || !lookups.Add(lookup)) continue;

                string stem = Identifier(path.name + " " + point.state.name);
                string member = stem;
                for (int suffix = 2; !names.Add(member); suffix++)
                    member = stem + suffix.ToString(CultureInfo.InvariantCulture);
                added.Append(indent).Append("private global::RobotFramework.GamePieceSystem.GamePieceState ")
                    .Append(member).Append(" => ").Append(lookup).Append("!;").Append(newline);
            }
        }
        if (end >= 0)
        {
            if (remaining == existing && added.Length == 0) return source;
            if (remaining.Length + added.Length > 0)
                return source.Remove(section + start.Length, existing.Length).Insert(section + start.Length, remaining + added);

            int afterSection = end + indent.Length + End.Length;
            if (source.IndexOf(newline, afterSection, StringComparison.Ordinal) == afterSection)
                afterSection += newline.Length;
            return source.Remove(section, afterSection - section);
        }
        if (added.Length == 0) return source;
        return source.Insert(classBody, newline + start + added + indent + End + newline);
    }

    private static string Lookup(string path, string id) => $"GetAnimationPoint({Literal(path.Trim())}, {Literal(id)})";

    private static string Identifier(string label)
    {
        string name = string.Concat(Regex.Matches(label, "[a-zA-Z0-9]+").Cast<Match>()
            .Select(word => char.ToUpperInvariant(word.Value[0]) + word.Value.Substring(1)));
        if (name.Length == 0) return "AnimationPoint";
        return char.IsDigit(name[0]) ? "_" + name : name;
    }

    private static string Literal(string value) => "\"" + string.Concat(value.Select(character => character switch
    {
        '"' => "\\\"",
        '\\' => "\\\\",
        _ when character < ' ' || character > '~' => $"\\u{(int)character:x4}",
        _ => character.ToString()
    })) + "\"";
}
