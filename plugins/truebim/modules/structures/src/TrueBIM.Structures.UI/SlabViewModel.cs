using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs;

namespace TrueBIM.Structures.UI
{
    // One instance per window. Only pure, immutable input leaves the UI thread.
    public sealed class SlabViewModel : IDisposable
    {
        readonly SlabSnapshot slab;
        readonly string blocked;
        readonly Action<string> trace;
        CancellationTokenSource pending;
        long revision;
        bool closed;
        public LayoutPlan Current { get; private set; }
        public string Blocked { get { return blocked; } }
        public bool CanWrite { get { return !closed && string.IsNullOrEmpty(blocked) && Current != null && Current.IsValid; } }
        public SlabViewModel(SlabSnapshot slab, string blocked, Action<string> trace)
        { this.slab = slab; this.blocked = blocked; this.trace = trace; }

        public void Invalidate()
        {
            ++revision;
            Current = null;
            if (pending != null) { pending.Cancel(); pending = null; }
        }

        public async Task Rebuild(SlabSettings input, Action<LayoutPlan> show, bool typing=true)
        {
            if (closed) return;
            if (pending!=null || Current!=null) Invalidate();
            long mine = revision;
            var job = pending = new CancellationTokenSource();
            var token = job.Token;
            var timer = Stopwatch.StartNew();
            try
            {
                // Batch keystrokes, but do not delay a complete profile or a toggle.
                // Yield first so a newer change in this dispatcher turn can cancel us.
                if (typing) await Task.Delay(40, token);
                else await Task.Yield();
                token.ThrowIfCancellationRequested();
                var start = timer.Elapsed.TotalMilliseconds;
                LayoutPlan plan = await Task.Run(() => SlabEngine.Build(slab, input, token, mine),token);
                if (closed || plan.Revision != revision || plan.HostKey != slab.Key || token.IsCancellationRequested) return;
                double compute = timer.Elapsed.TotalMilliseconds - start;
                Current = plan;
                show(plan);
                if (trace != null) trace(string.Format(CultureInfo.InvariantCulture,
                    "plan rev={0} bars={1} compute_ms={2:F2} dispatch_to_preview_ms={3:F2}", mine, plan.Bars.Count,compute,timer.Elapsed.TotalMilliseconds));
            }
            catch (OperationCanceledException) { if (!token.IsCancellationRequested) throw; }
            finally
            {
                if (pending == job) pending = null;
                job.Dispose();
            }
        }
        public void Dispose() { closed = true; Invalidate(); }
    }

    // Only names + diameters are portable across documents. Never serialize model IDs.
    public static class Profile
    {
        public static string Describe(BarTypeSpec t)
        {
            return t.Name + "  Ø" + t.Diameter.ToString("0.###",CultureInfo.InvariantCulture)
                + "  Dг" + t.BendDiameter.ToString("0.###",CultureInfo.InvariantCulture);
        }

        public static void Save(string path, IDictionary<string,string> values)
        {
            // Older clients must refuse layouts with per-side row counts or
            // pier constraints rather than silently dropping those choices.
            var root = new XElement("KR.Rebar",new XAttribute("version","2"));
            foreach (var item in values.OrderBy(x => x.Key,StringComparer.Ordinal))
                root.Add(new XElement("field",new XAttribute("name",item.Key),item.Value ?? ""));
            new XDocument(root).Save(path);
        }
        public static IDictionary<string,string> Read(string path)
        {
            var options = new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,
                XmlResolver=null,MaxCharactersInDocument=65536 };
            using(var reader=XmlReader.Create(path,options))
            {
                var root = XDocument.Load(reader).Root;
                if(root==null || root.Name!="KR.Rebar" ||
                   ((string)root.Attribute("version")!="1" && (string)root.Attribute("version")!="2"))
                    throw new InvalidDataException("Проверьте версию и формат профиля TrueBIM.Structures.");
                return root.Elements("field").ToDictionary(e=>(string)e.Attribute("name"),e=>e.Value,StringComparer.Ordinal);
            }
        }
    }
}
