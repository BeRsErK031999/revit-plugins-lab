using System.Collections.Generic;
using System.Globalization;
using System.Windows.Controls;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.UI
{
    // Per open document. No model objects, window references, previews,
    // per-opening assignments or write confirmations survive a dialog.
    public sealed class ReinforcementDrafts
    {
        internal readonly Dictionary<string,object> Slab = new Dictionary<string,object>();
        internal readonly HashSet<string> Linked = new HashSet<string>();
        internal bool ToAxis;
        internal int MeasureRow;

        internal Dictionary<string,string> Opening = new Dictionary<string,string>();
        internal string FrameKey
        {
            get
            {
                string key;
                return Opening.TryGetValue("FrameKey", out key) ? key : null;
            }
            set { Opening["FrameKey"] = value; }
        }

        // The unified host can also run the alternate opening dialog.
        // Common inputs must follow the document across both entry points.
        public void ShareOpeningInputs(Dictionary<string,string> inputs)
        {
            if (inputs == null || inputs == Opening) return;
            foreach (var item in Opening)
                if (!inputs.ContainsKey(item.Key)) inputs.Add(item.Key, item.Value);
            Opening = inputs;
        }

        internal static bool TryGap(string text, out double gap)
        {
            return double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out gap) && gap > .001 && gap <= 10000000;
        }

        public double OpeningGap
        {
            get
            {
                string text;
                double gap;
                // Incomplete edits are shown for correction, but must never
                // prevent reading the next floor before its dialog appears.
                return Opening.TryGetValue("GroupGap", out text) && TryGap(text, out gap) ? gap : 150;
            }
        }
    }

    public partial class SlabWindow
    {
        // Model defaults belong to each new host until explicitly overridden.
        readonly HashSet<string> modelDefaults = new HashSet<string>
            { "TopCover", "BottomCover", "SideCover", "OpeningCover" };

        void RestoreInputs(ReinforcementDrafts draft)
        {
            // BuildForm has created this floor's fields. Restore in the same
            // paused batch so there is only one dimension update and preview.
            foreach (var pair in fields)
            {
                object value;
                if (!draft.Slab.TryGetValue(pair.Key, out value)) continue;
                modelDefaults.Remove(pair.Key);
                var previous = value as BarTypeSpec;
                if (previous != null) value = CurrentIndex(previous);
                SetValue(pair.Value, value);
                if (!draft.Linked.Contains(pair.Key)) linked.Remove(pair.Key);
            }
            linkEnd.IsChecked = linked.Contains("EndCover");
            dimensionRow = draft.MeasureRow;
            measureRow.SelectedIndex = dimensionRow;
            measuredToAxis = draft.ToAxis;
            useAxis.IsChecked = measuredToAxis;
        }

        int CurrentIndex(BarTypeSpec previous)
        {
            for (int i = 0; i < types.Count; i++)
            {
                var current = types[i];
                if (current.Key == previous.Key && current.Version == previous.Version &&
                    current.Diameter == previous.Diameter && current.NominalDiameter == previous.NominalDiameter &&
                    current.BendDiameter == previous.BendDiameter) return i;
            }
            return -1;
        }

        // Also attached after the user accepts a model reread. A discarded
        // candidate window must not overwrite edits in the visible one.
        public void RememberInputs(ReinforcementDrafts draft)
        {
            Closed += delegate
            {
                foreach (var pair in fields)
                {
                    if (modelDefaults.Contains(pair.Key) && !(measuredToAxis && pair.Key == "SideCover")) continue;
                    var type = pair.Value as ComboBox;
                    // Store the immutable type description, never an index in
                    // a potentially reordered catalog. Keep raw text even
                    // while incomplete, unlike a validated XML profile.
                    draft.Slab[pair.Key] = type != null && type.SelectedIndex >= 0
                        ? types[type.SelectedIndex] : GetValue(pair.Value);
                    if (linked.Contains(pair.Key)) draft.Linked.Add(pair.Key);
                    else draft.Linked.Remove(pair.Key);
                }
                draft.MeasureRow = dimensionRow;
                draft.ToAxis = measuredToAxis;
            };
        }
    }
}
