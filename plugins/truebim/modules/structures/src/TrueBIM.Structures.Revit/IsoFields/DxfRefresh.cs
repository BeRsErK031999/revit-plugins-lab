using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.Revit.IsoFields
{
    // One active plan, at most one read in flight. Idling never waits for a
    // worker. The worker has only portable data, never a document or a view.
    internal static class DxfRefresh
    {
        private sealed class Link
        {
            internal string Host, Field, Stamp;
            internal SlabSnapshot Slab;
            internal double Angle;
            internal IsoDxfSetup Setup;
            internal long Next;
        }
        private sealed class Probe
        {
            internal string Stamp;
            internal DxfPlan.Frame Frame;
            internal Exception Error;
        }
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly List<Link> Links = new List<Link>();
        private static readonly Dictionary<string, string> Errors = new Dictionary<string, string>();
        private static Document current;
        private static string plan;
        private static long next;
        private static Task<Probe> pending;
        private static Link updating;
        private static CancellationTokenSource cancel;

        internal static void Start(UIControlledApplication host)
        {
            host.Idling += Idle;
            host.ControlledApplication.DocumentClosing += Closing;
        }
        internal static void Stop(UIControlledApplication host)
        {
            host.Idling -= Idle;
            host.ControlledApplication.DocumentClosing -= Closing;
            Invalidate();
        }

        private static void Closing(object sender, Autodesk.Revit.DB.Events.DocumentClosingEventArgs e)
        {
            if (current != null && e.Document.Equals(current)) Invalidate();
        }

        internal static void Invalidate()
        {
            current = null;
            plan = null;
            next = 0;
            Links.Clear();
            Errors.Clear();
            if (cancel != null) { cancel.Cancel(); cancel.Dispose(); cancel = null; }
            var old = pending;
            updating = null;
            pending = null;
            if (old != null)
                old.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) t.Result.Frame?.Dispose(); },
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        internal static string Warning(string host)
        {
            return Errors.TryGetValue(host, out var text) ? text : null;
        }

        private static void Idle(object sender, IdlingEventArgs e)
        {
            try { Tick(sender as UIApplication); }
            catch (Exception ex)
            {
                Invalidate();
                next = Clock.ElapsedMilliseconds + 15000;
                Log.Error("dxf.idle", ex);
            }
        }

        internal static void Tick(UIApplication app)
        {
            var now = Clock.ElapsedMilliseconds;
            if (now < next || app == null || AtomicUpdate.IsPending || App.Active != null) return;
            next = now + (pending == null ? 1100 : 250);
            var active = app.ActiveUIDocument;
            var doc = active?.Document;
            var view = active?.ActiveView;
            if (view == null || doc.IsFamilyDocument || doc.IsLinked || !IsoOverlay.Supported(view))
            {
                if (current != null) Invalidate();
                return;
            }
            if (doc.IsReadOnly || doc.IsModifiable) return;
            if (current == null || !doc.Equals(current) || plan != view.UniqueId)
            {
                Invalidate();
                current = doc;
                plan = view.UniqueId;
                // One collector per plan, even when many slabs have overlays.
                foreach (var group in IsoOverlay.DxfHosts(view).GroupBy(x => x.Key))
                {
                    var id = group.Key;
                    if (string.IsNullOrEmpty(id)) continue;
                    try
                    {
                        if (!(doc.GetElement(id) is Floor floor)) continue;
                        if (group.Count() != 1)
                            throw new InvalidOperationException("Найдено несколько подложек DXF одной плиты на плане.");
                        var field = group.First().Value;
                        var slab = SlabReader.Read(floor);
                        var setup = DxfPlan.Resolve(floor, view, slab, field);
                        if (setup != null && setup.AutoRefresh)
                            Links.Add(new Link { Host = id, Field = field, Setup = setup, Slab = slab,
                                Angle = IsoOverlay.Angle(slab, view) });
                    }
                    catch (Exception ex) { Fail(id, ex); }
                }
            }

            if (pending != null)
            {
                if (!pending.IsCompleted) return;
                var result = pending.GetAwaiter().GetResult();
                var link = updating;
                updating = null;
                pending = null;
                cancel.Dispose();
                cancel = null;
                link.Next = now + 3000;
                using (result.Frame)
                {
                    if (result.Error != null)
                    {
                        Fail(link.Host, result.Error);
                        link.Next = now + 12000;
                        return;
                    }
                    link.Stamp = result.Stamp;
                    if (result.Frame == null) { Errors.Remove(link.Host); return; }
                    try
                    {
                        if (!(doc.GetElement(link.Host) is Floor floor) ||
                            IsoOverlay.DxfField(floor, view) != link.Field ||
                            !IsoOverlay.SameSlab(SlabReader.Read(floor), link.Slab) ||
                            DxfPlan.Resolve(floor, view, link.Slab, link.Field) == null)
                            throw new InvalidOperationException("Плита, вид или подложка изменились. Проверьте привязку.");
                        DxfPlan.Commit(floor, view, link.Slab, result.Frame, false);
                        link.Setup = result.Frame.Setup;
                        link.Field = IsoOverlay.DxfField(floor, view);
                        Errors.Remove(link.Host);
                    }
                    catch (Exception ex)
                    {
                        Links.Remove(link);
                        Fail(link.Host, ex);
                    }
                    return;
                }
            }
            if (Links.Count == 0) return;
            var target = Links.FirstOrDefault(x => x.Next <= now);
            if (target == null) return;
            updating = target;
            Links.Remove(target);
            Links.Add(target);
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            pending = Task.Run(() => Inspect(target, token));
        }

        private static void Fail(string id, Exception ex)
        {
            var text = "Автообновление DXF приостановлено. " + ex.Message;
            if (Warning(id) != text) Log.Error("dxf.refresh", ex);
            Errors[id] = text;
        }

        private static string Stamp(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists) throw new IOException("Исходный DXF недоступен. Сохранена прежняя подложка.");
            return file.Length + "/" + file.LastWriteTimeUtc.Ticks;
        }

        private static async Task<Probe> Inspect(Link link, CancellationToken token)
        {
            try
            {
                var setting = link.Setup.Copy();
                var stamp = Stamp(setting.Path);
                if (stamp == link.Stamp) return new Probe { Stamp = stamp };
                await Task.Delay(750, token).ConfigureAwait(false);
                if (stamp != Stamp(setting.Path)) return new Probe();
                var geo = setting.Read(token);
                if (link.Setup.Hash == setting.Hash) return new Probe { Stamp = stamp };
                token.ThrowIfCancellationRequested();
                return new Probe { Stamp = stamp,
                    Frame = DxfPlan.Prepare(link.Slab, link.Angle, setting, geo, token) };
            }
            catch (OperationCanceledException) { return new Probe(); }
            catch (Exception ex) { return new Probe { Error = ex }; }
        }
    }
}
