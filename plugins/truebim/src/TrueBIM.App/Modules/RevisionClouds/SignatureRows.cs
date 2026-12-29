#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.RevisionClouds
{
    internal static class SignatureRows
    {
        public static int Slot(string name)
        {
            var m = Regex.Match(Names.Key(name), @"^СТРОКАИ([0-9]{2})\.ПОДПИСЬ$");
            return m.Success ? Int32.Parse(m.Groups[1].Value) : 0;
        }

        public static bool IsBlankType(string name)
        {
            string key = Regex.Replace(Names.Key(name), @"[•()._\-]", "");
            return key=="НЕТПОДПИСИ" || key=="БЕЗПОДПИСИ" ||
                   key=="ПОДПИСЬНЕТПОДПИСИ" || key=="ПОДПИСЬБЕЗПОДПИСИ";
        }

        // Signature fields are fixed to the first physical rows, counted from the bottom.
        // The last-four filter used for sheet status/count fields does not apply here.
        // One-based destination -> original slot. Source 0 clears a vacated row.
        public static Dictionary<int,int> Moves(long[] before, long[] after, long revision, int capacity)
        {
            var changes = new Dictionary<int,int>();
            if (before.SequenceEqual(after)) return changes;
            if (!before.Where(id=>id!=revision).SequenceEqual(after))
                throw new InvalidOperationException("Неожиданно изменился состав ведомости листа.");
            var oldRows = before.Take(capacity).ToArray();
            var newRows = after.Take(capacity).ToArray();
            for (int i=0; i<oldRows.Length; ++i)
            {
                int source = i<newRows.Length ? Array.IndexOf(oldRows,newRows[i])+1 : 0;
                if (source!=i+1) changes.Add(i+1,source);
            }
            return changes;
        }
    }
}
