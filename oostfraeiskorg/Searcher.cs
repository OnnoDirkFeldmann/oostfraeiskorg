using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using System.IO;
using DotVVM.Framework.Controls;
using System.Linq;
using System.Data;
using System.Text.RegularExpressions;
using System;
using oostfraeiskorg.Services;

namespace oostfraeiskorg;

public class Searcher
{
    private static SearchCacheService _cacheService;

    /// <summary>
    /// Sets the cache service to use for search result caching
    /// </summary>
    public static void SetCacheService(SearchCacheService cacheService)
    {
        _cacheService = cacheService;
    }

    /// <summary>
    /// Translation dictionary for database column names (German to English)
    /// </summary>
    private static readonly Dictionary<string, string> ColumnTranslationsEnglish = new(StringComparer.OrdinalIgnoreCase)
    {
        { "Ostfriesisch", "East Frisian" },
        { "Deutsch", "German" },
        { "Englisch", "English" },
        { "Artikel", "Article" },
        { "Wortart", "Part of speech" },
        { "Plural", "Plural" },
        { "Nebenformen", "Dialectal forms" },
        { "Etymologie", "Etymology" },
        { "Standardform", "Standard form" },
        { "Zuordnung", "Category" },
        { "Nummer", "Number" },
        { "Genus", "Gender" },
        { "Bemerkung", "Remark" },
        { "Beispiel", "Example" },
        { "Herkunft", "Origin" },
        { "Konjugation", "Conjugation"},
        { "Kommentar", "Comment"},
    };

    public static IQueryable<DictionaryEntry> SearchAndFill(string searchString, string searchDirection, string fullTextSearch)
    {
        // Try to get cached results first
        if (_cacheService != null && _cacheService.TryGetCachedResults(searchString, searchDirection, fullTextSearch, out var cachedResults))
        {
            return cachedResults;
        }

        var dictionaryEntries = new List<DictionaryEntry>();

        string notFoundMessage = "";
        string needInputMessage = "";
        var language = Languages.German;
        string dialectalString = "";
        searchString = searchString.Trim();
        var displaySearchString = searchString;

        switch (searchDirection)
        {
            case "de>frs":
            case "frs>de":
                notFoundMessage = $"Es sind keine Daten für die Suche '{displaySearchString}' gefunden worden";
                needInputMessage = "Sie müssen mindestens ein Wort eingeben";
                language = Languages.German;
                dialectalString = "dialektal";
                break;
            case "en>frs":
            case "frs>en":
                notFoundMessage = $"No data found for '{displaySearchString}'";
                needInputMessage = "you have to enter at least one word";
                language = Languages.English;
                dialectalString = "dialectal";
                break;
        }

        if (displaySearchString.Equals(string.Empty))
        {
            dictionaryEntries.Add(new DictionaryEntry("", "Jii mautent minst äin woord ingeeven", "", "", needInputMessage, 0));
            return dictionaryEntries.AsQueryable();
        }

        var dataBaseConnection = DataBaseConnection.GetConnection(oostfraeiskorg.Server.MapPath(""));
        var sqlcmd = new SqliteCommand
        {
            Connection = dataBaseConnection
        };

        switch (searchDirection.ToLower())
        {
            case "de>frs":
                SearchStrings.DeFrs(fullTextSearch, ref searchString, ref sqlcmd);
                break;
            case "frs>de":
                SearchStrings.FrsDe(fullTextSearch, ref searchString, ref sqlcmd);
                break;
            case "en>frs":
                SearchStrings.EnFrs(fullTextSearch, ref searchString, ref sqlcmd);
                break;
            case "frs>en":
                SearchStrings.FrsEn(fullTextSearch, ref searchString, ref sqlcmd);
                break;
        }

        var searchstrParamUpper = new SqliteParameter()
        {
            ParameterName = "@searchstrupper",
            Value = searchString.ToUpper()
        };
        var searchstrParamLower = new SqliteParameter()
        {
            ParameterName = "@searchstrlower",
            Value = searchString.ToLower()
        };
        var searchstrParam = new SqliteParameter()
        {
            ParameterName = "@searchstr",
            Value = searchString
        };

        sqlcmd.Parameters.Add(searchstrParamUpper);
        sqlcmd.Parameters.Add(searchstrParamLower);
        sqlcmd.Parameters.Add(searchstrParam);
        sqlcmd.Prepare();

        var reader = sqlcmd.ExecuteReader();
        var dictionaryRows = new List<DictionaryRow>();

        Console.Write("start reading dictionary");

        while (reader.Read())
        {
            var values = new DictionaryRow();
            values.ID = reader.GetInt64("ID");
            values.Ostfriesisch = reader.GetValue("Ostfriesisch").ToString();
            values.Deutsch = reader.GetValue("Deutsch").ToString();
            values.Englisch = reader.GetValue("Englisch").ToString();
            values.Artikel = reader.GetValue("Artikel").ToString();
            values.Nebenformen = reader.GetValue("Nebenformen").ToString();
            values.Standardform = reader.GetValue("Standardform").ToString();
            values.Wortart = GetColumnValueSafe(reader, "Wortart");
            values.Zuordnung = GetColumnValueSafe(reader, "Zuordnung");
            values.Nummer = GetColumnValueSafe(reader, "Nummer");
            dictionaryRows.Add(values);
        }

        reader.Close();

        dataBaseConnection.Close();

        Console.Write("finished reading dictionary");

        // Build entries
        var allEntries = new List<DictionaryEntry>();

        foreach (var dictionaryRow in dictionaryRows)
        {
            var eastFrisianString = dictionaryRow.Ostfriesisch;
            eastFrisianString += !dictionaryRow.Artikel.Equals("-") ? $" ({dictionaryRow.Artikel})" : "";
            var eastFrisianSecondaryForm = !dictionaryRow.Nebenformen.Equals("-") ? $"[{dialectalString}: {dictionaryRow.Nebenformen}]" : "";
            var eastFrisianStandardForm = !dictionaryRow.Standardform.Equals("-") ? $"[{dictionaryRow.Standardform}]" : "";

            string translationText = language == Languages.German ? dictionaryRow.Deutsch : dictionaryRow.Englisch;
            bool isPhrase = dictionaryRow.Wortart.Equals("Phrase", StringComparison.OrdinalIgnoreCase);
            string phraseParent = dictionaryRow.Zuordnung.Trim();
            if (phraseParent.Equals("-")) phraseParent = "";

            var dictionaryEntry = new DictionaryEntry(
                dictionaryRow.Ostfriesisch,
                eastFrisianString,
                eastFrisianSecondaryForm,
                eastFrisianStandardForm,
                translationText,
                dictionaryRow.ID,
                dictionaryRow.Nummer,
                isPhrase,
                phraseParent
            );

            if (!dictionaryRow.ID.Equals(0))
            {
                string mp3 = $"{oostfraeiskorg.Server.MapPath("")}/wwwroot/rec/{dictionaryRow.Ostfriesisch}.mp3";
                if (File.Exists(mp3))
                {
                    dictionaryEntry.SoundFile = true;
                    dictionaryEntry.MP3 = dictionaryRow.Ostfriesisch;
                }
            }

            dictionaryEntry.Wortart = dictionaryRow.Wortart;
            dictionaryEntry.StandardReference = ParseStandardReference(dictionaryRow.Standardform);
            allEntries.Add(dictionaryEntry);
        }

        // Separate words and phrases
        var words = allEntries.Where(e => !e.IsPhrase).ToList();
        var phrases = allEntries.Where(e => e.IsPhrase).ToList();

        // Sort words by relevance: prioritize entries where search term appears first in translation
        words = SortByRelevance(words, displaySearchString, searchDirection);

        // Build a lookup of words by their East Frisian name and entrynumber
        var wordLookup = new Dictionary<string, DictionaryEntry>(StringComparer.Ordinal);
        foreach (var word in words)
        {
            // Extract base word (before any parenthesis)
            var baseWord = word.Number.Equals("-") ? word.Frisian : $"{word.Frisian}={word.Number}";
            if (!wordLookup.ContainsKey(baseWord))
            {
                wordLookup[baseWord] = word;
            }
        }

        // Assign phrases to their parent words
        var orphanPhrases = new List<DictionaryEntry>();
        foreach (var phrase in phrases)
        {
            if (!string.IsNullOrEmpty(phrase.PhraseParent) && wordLookup.TryGetValue(phrase.PhraseParent, out var parentWord))
            {
                parentWord.Phrases.Add(phrase);
            }
            else
            {
                // Orphan phrase (no matching parent in results)
                orphanPhrases.Add(phrase);
            }
        }

        // Build final list: words (with their phrases attached), then orphan phrases at the bottom
        dictionaryEntries.AddRange(words);
        dictionaryEntries.AddRange(orphanPhrases);

        if (allEntries.Count == 0)
        {
            var dictionaryEntry = new DictionaryEntry("", "D'r bünt kiin dóóten föör d' söyek '" + displaySearchString + "' funnen worden", "", "", notFoundMessage, 0);
            dictionaryEntries.Add(dictionaryEntry);
        }

        var results = dictionaryEntries.AsQueryable();
        
        // Cache the results for future requests
        _cacheService?.CacheResults(displaySearchString, searchDirection, fullTextSearch, results);
        
        return results;
    }

    /// <summary>
    /// Sorts dictionary entries by relevance based on where the search term appears.
    /// Priority order:
    /// 0. Search term is the first item, not labelled as figurative or regional usage
    /// 1. Search term is an exact item later in the list
    /// 2. Search term starts the first item as a phrase
    /// 3. Search term starts another item as a phrase
    /// 4. Search term only appears in a figurative/register item, or is contained in other text
    /// Labels like "anatom.:" and brackets are removed before comparing.
    /// Places, interjections and exclamations are capped at level 4.
    /// Within a level the position of the match counts, then alphabetical by Frisian word.
    /// </summary>
    private static List<DictionaryEntry> SortByRelevance(List<DictionaryEntry> entries, string searchTerm, string searchDirection)
    {
        var searchLower = searchTerm.ToLower();
        bool searchingFrisian = searchDirection.StartsWith("frs>", StringComparison.OrdinalIgnoreCase);

        var ownRelevance = entries.ToDictionary(e => e, e => GetRelevance(e, searchLower, searchingFrisian));
        var byWord = entries.GroupBy(e => e.Frisian).ToDictionary(g => g.Key, g => g.ToList());

        return entries
            .OrderBy(entry => GetEffectiveRelevance(entry, ownRelevance, byWord, new HashSet<DictionaryEntry>()))
            .ThenBy(entry => entry.Frisian, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static (int Level, int Sub, int Position, int Ref) GetEffectiveRelevance(
        DictionaryEntry entry,
        Dictionary<DictionaryEntry, (int Level, int Sub, int Position)> ownRelevance,
        Dictionary<string, List<DictionaryEntry>> byWord,
        HashSet<DictionaryEntry> visiting)
    {
        var (level, sub, position) = ownRelevance[entry];
        var reference = entry.StandardReference;
        if (string.IsNullOrEmpty(reference) || reference == entry.Frisian
            || !byWord.TryGetValue(reference, out var targets) || visiting.Contains(entry))
            return (level, sub, position, 0);

        visiting.Add(entry);
        (int Level, int Sub, int Position, int Ref)? best = null;
        foreach (var target in targets)
        {
            var candidate = GetEffectiveRelevance(target, ownRelevance, byWord, visiting);
            if (best == null || candidate.CompareTo(best.Value) < 0)
                best = candidate;
        }
        visiting.Remove(entry);

        if (best == null)
            return (level, sub, position, 0);
        return (best.Value.Level, best.Value.Sub, best.Value.Position, 1);
    }

    private static string ParseStandardReference(string standardform)
    {
        if (string.IsNullOrWhiteSpace(standardform))
            return null;
        var reference = standardform.Replace(">>", "").Trim();
        return reference.Length == 0 || reference == "-" ? null : reference;
    }

    private static (int Level, int Sub, int Position) GetRelevance(DictionaryEntry entry, string searchLower, bool searchingFrisian)
    {
        string textToCheck = searchingFrisian ? entry.Frisian : entry.Translation;
        if (string.IsNullOrEmpty(textToCheck))
            return (5, 0, 0);

        var textLower = textToCheck.ToLower();
        int shortForm = IsShortForm(entry.Translation) ? 100 : 0;

        if (CappedWortarten.Contains(entry.Wortart ?? ""))
            return textLower.Contains(searchLower) ? (4, shortForm, 0) : (5, shortForm, 0);

        var items = NormalizeItems(textLower);
        if (items.Count == 0)
            return (5, shortForm, 0);

        var (first, firstDemoted) = items[0];
        if (!firstDemoted && IsExactOrCommaMatch(first, searchLower))
            return (0, shortForm, 0);

        for (int i = 1; i < items.Count; i++)
        {
            if (!items[i].Demoted && IsExactOrCommaMatch(items[i].Text, searchLower))
                return (1, shortForm, i);
        }

        for (int i = 0; i < items.Count; i++)
        {
            if (!items[i].Demoted && IsCommaPartMatch(items[i].Text, searchLower))
                return (1, shortForm + 1, i);
        }

        if (!firstDemoted && first.StartsWith(searchLower + " "))
            return (2, shortForm, 0);

        for (int i = 0; i < items.Count; i++)
        {
            if (!items[i].Demoted && items[i].Text.StartsWith(searchLower + " "))
                return (3, shortForm, i);
        }

        for (int i = 0; i < items.Count; i++)
        {
            if (IsExactOrCommaMatch(items[i].Text, searchLower) || IsCommaPartMatch(items[i].Text, searchLower) || items[i].Text.StartsWith(searchLower + " "))
                return (4, shortForm + 1, i);
        }

        if (textLower.Contains(searchLower))
            return (4, shortForm, 0);

        return (5, shortForm, 0);
    }

    private static bool IsCommaPartMatch(string item, string searchTerm)
    {
        return item.Split(',').Select(part => part.Trim()).Contains(searchTerm);
    }

    private static List<(string Text, bool Demoted)> NormalizeItems(string textLower)
    {
        var items = new List<(string Text, bool Demoted)>();
        foreach (var raw in textLower.Split(';'))
        {
            var s = raw.Trim();
            if (s.Length == 0)
                continue;

            bool demoted = false;
            if (s.Contains(':') || s.Contains('('))
            {
                var label = LabelPattern.Match(s);
                if (label.Success)
                {
                    var name = label.Groups[1].Value;
                    demoted = DemotedLabels.Contains(name) || name.StartsWith("fig", StringComparison.OrdinalIgnoreCase);
                    s = s.Substring(label.Length);
                }
                s = ParenthesisPattern.Replace(s, "").Trim().TrimEnd(',').Trim();
                s = WhitespacePattern.Replace(s, " ");
            }
            items.Add((s, demoted));
        }
        return items;
    }

    private static bool IsShortForm(string translation)
    {
        return translation != null && translation.Contains("(Kurzform", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Regex LabelPattern = new Regex(@"^((?:[mw]\. ?Vn)|[^\s:;,()]{1,25}?)\.?\s*:\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ParenthesisPattern = new Regex(@"\s*\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex WhitespacePattern = new Regex(@"\s+", RegexOptions.Compiled);
    private static readonly HashSet<string> DemotedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "geogr", "nn", "m. vn", "w. vn", "scherz", "scherzh", "kinderspr", "kinderr", "schimpfw", "vulg", "ugs", "abw"
    };
    private static readonly HashSet<string> CappedWortarten = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Ortsname", "Ausruf", "Interjektion"
    };

    /// <summary>
    /// Checks if the item is an exact match for the search term, or if it's the search term 
    /// followed by a comma (e.g., "gehen, laufen" where we're searching for "gehen").
    /// </summary>
    private static bool IsExactOrCommaMatch(string item, string searchTerm)
    {
        // Exact match
        if (item.Equals(searchTerm))
            return true;

        // Match with comma after (e.g., "gehen, laufen" matches "gehen")
        if (item.StartsWith(searchTerm + ","))
            return true;

        // Also handle case where there might be spaces around comma
        if (item.StartsWith(searchTerm + " ,"))
            return true;

        return false;
    }

    /// <summary>
    /// Checks if the search term appears as a standalone word or at the start of a list item.
    /// </summary>
    private static bool IsStandaloneMatch(string text, string searchTerm)
    {
        // Split by common separators (semicolon, comma)
        var parts = text.Split([';', ','], StringSplitOptions.RemoveEmptyEntries);
        
        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            // Check if this part equals the search term exactly
            if (trimmed.Equals(searchTerm))
                return true;
        }
        
        return false;
    }

    public static string GetPopUpBody(long wordId, Languages language = Languages.German)
    {
        string body = "";

        var dataBaseConnection = DataBaseConnection.GetConnection(oostfraeiskorg.Server.MapPath(""));
        var sqlCommand = new SqliteCommand();
        sqlCommand.Connection = dataBaseConnection;
        sqlCommand.CommandText = "SELECT * FROM WB Where ID ='" + wordId + "'";
        var reader = sqlCommand.ExecuteReader();

        var titles = new List<string>();
        var data = new List<string>();
        while (reader.Read())
        {
            try
            {
                int i = 1;
                while (true)
                {
                    if (i != 2)
                    {
                        titles.Add(reader.GetName(i));
                        data.Add(reader.GetValue(i).ToString());
                    }
                    else
                    {
                        titles.Add(reader.GetName(i));
                        data.Add(reader.GetValue(i).ToString());
                    }
                    i++;
                }
            }
            catch
            {
            }
        }
        reader.Close();
        dataBaseConnection.Close();

        var notEmptyTitles = new List<string>();
        var notEmptyData = new List<string>();
        for (int j = 0; j < data.Count; j++)
        {
            if (!data[j].Equals(string.Empty) && !data[j].Equals("-"))
            {
                notEmptyTitles.Add(titles[j]);
                notEmptyData.Add(data[j]);
            }
        }

        for (int j = 0; j < notEmptyData.Count; j++)
        {
            string displayTitle = language == Languages.English
                ? TranslateColumnName(notEmptyTitles[j])
                : notEmptyTitles[j];
            body += "<tr valign=\"top\"><th valign=\"top\"><p>" + displayTitle + ":</p></th><td valign=\"top\"><p>" + notEmptyData[j] + "</p></td ></tr>";
        }

        body = "<table class=\"table\">" + body + "</table>";
        body = body.Replace("'", "&#39;");
        body = body.Replace("\"", "&#34;");
        body = body.Replace("\r", "");
        body = body.Replace("\n", "");

        return body;
    }

    /// <summary>
    /// Translates a German column name to English. Returns original if no translation found.
    /// </summary>
    private static string TranslateColumnName(string germanName)
    {
        return ColumnTranslationsEnglish.TryGetValue(germanName, out var englishName)
            ? englishName
            : germanName;
    }

    private static string GetColumnValueSafe(SqliteDataReader reader, string columnName)
    {
        try
        {
            int ordinal = reader.GetOrdinal(columnName);
            return reader.GetValue(ordinal)?.ToString() ?? "-";
        }
        catch (ArgumentOutOfRangeException)
        {
            return "-";
        }
    }
}