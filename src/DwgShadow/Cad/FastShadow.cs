using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Clipper2Lib;
using DwgShadow.Core;

namespace DwgShadow.Cad
{
    public static partial class ShadowRunner
    {
        // ================================================================== FSHD

        /// <summary>
        /// Fast shadow for good-looking plans: the user picks two points; the vector sets the shadow
        /// direction and the shadow length of the tallest building. Other buildings scale by their own
        /// height (from labels where present, the default floors elsewhere). A live preview follows the cursor.
        /// </summary>
        /// <param name="saveSettings">Called when the user changes the default floors.</param>
        public static void Fast(Document doc, ShadowSettings s, Action saveSettings)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;

            // Heights always come from labels when there are any; the default floors cover the rest.
            ShadowSettings fs = s.Clone();
            fs.HeightMode = HeightMode.FromText;
            string err = ValidateFast(fs);
            if (err != null) { ed.WriteMessage("\n" + L.T("msg.prefix") + err); return; }

            Plan plan = PickSources(doc, fs);
            if (plan == null) return;

            // ---- first point (keywords: change default floors, pick buildings instead of the layer)
            Point3d p1;
            while (true)
            {
                var po = new PromptPointOptions(L.T("fs.p1")) { AppendKeywordsToMessage = true };
                po.Keywords.Add("Floors", L.T("fs.kw.floors"), L.T("fs.kw.floors"));
                po.Keywords.Add("Select", L.T("fs.kw.select"), L.T("fs.kw.select"));
                PromptPointResult pr = ed.GetPoint(po);
                if (pr.Status == PromptStatus.Keyword && pr.StringResult == "Floors")
                {
                    if (AskFloors(ed, s, fs)) saveSettings();
                    continue;
                }
                if (pr.Status == PromptStatus.Keyword && pr.StringResult == "Select")
                {
                    fs.SourceMode = SourceMode.Selection;
                    Plan picked = PickSources(doc, fs);
                    if (picked == null) return;
                    plan = picked;
                    continue;
                }
                if (pr.Status != PromptStatus.OK) return;
                p1 = pr.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                break;
            }

            string target = fs.OutputLayer.Trim();
            bool IsTarget(string l) => string.Equals(l, target, StringComparison.OrdinalIgnoreCase);

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                PrepareRemoval(tr, db, fs, plan, IsTarget);
                Input input = ReadInput(db, fs, plan, true);
                if (input == null) { Msg(ed, "msg.noclosed"); return; }
                ReportLabels(ed, fs, input);

                // Hide the shadows that will be replaced, so the preview is not mixed with them.
                // Esc aborts the transaction and brings them back.
                foreach (ObjectId id in plan.Delete)
                    if (!id.IsErased && tr.GetObject(id, OpenMode.ForWrite) is Entity e) e.Visible = false;
                tr.TransactionManager.QueueForGraphicsFlush();
                doc.TransactionManager.FlushGraphics();

                // ---- second point with live preview
                ShadowDirection dir;
                double hMax, length;
                while (true)
                {
                    var jig = new FastShadowJig(p1, input, fs);
                    PromptResult res = ed.Drag(jig);
                    if (res.Status == PromptStatus.Keyword && res.StringResult == "Floors")
                    {
                        if (AskFloors(ed, s, fs))
                        {
                            saveSettings();
                            for (int i = 0; i < input.Buildings.Count; i++)
                                if (!input.Labeled[i]) input.Buildings[i].HeightM = fs.FixedHeightM;
                        }
                        continue;
                    }
                    if (res.Status != PromptStatus.OK) return;
                    if (!jig.TryGetDirection(out dir, out hMax, out length)) { Msg(ed, "fs.zero"); return; }
                    break;
                }

                ShadowResult r = ShadowCalc.Compute(input.Buildings, dir, fs.UnitsPerMeter, fs.SubtractFootprints);
                if (plan.Partial && fs.ReplacePrevious)
                {
                    for (int iter = 0; iter < 5 && TakeOverlapping(plan, r.Union); iter++)
                    {
                        input = ReadInput(db, fs, plan, true);
                        r = ShadowCalc.Compute(input.Buildings, dir, fs.UnitsPerMeter, fs.SubtractFootprints);
                    }
                }

                List<PolygonWithHoles> polys = ShadowGeometry.ToPolygons(r.Union, MinArea(fs));
                List<List<int>> owners = ShadowCalc.Attribute(polys, r);
                var w = new CadWriter(db, tr);
                w.EnsureLayer(target, fs.ColorIndex);
                int removed = w.Erase(plan.Delete);
                for (int i = 0; i < polys.Count; i++)
                    w.WritePolygon(polys[i], target, fs.ColorIndex, fs.DrawContour, fs.DrawHatch, fs, SourceRefs(input, owners[i], dir));
                if (fs.HatchToBack) w.PlaceUnderBuildings(input.Contours.Select(c => c.Id));
                tr.Commit();

                Msg(ed, "fs.done", dir.DirectionDeg, hMax, length / fs.UnitsPerMeter, dir.AltitudeDeg);
                Msg(ed, "msg.done", input.Buildings.Count, polys.Count, target);
                Report(ed, fs, plan, input, r.Failed, w, removed);
            }
        }

        static string ValidateFast(ShadowSettings s)
        {
            if (s.SourceMode == SourceMode.Layer && string.IsNullOrWhiteSpace(s.SourceLayer)) return L.T("v.layer");
            if (!(s.Floors > 0 && s.Floors <= 300)) return L.T("v.floors");
            if (!(s.FloorHeight > 0 && s.FloorHeight <= 20)) return L.T("v.floorh");
            if (string.IsNullOrWhiteSpace(s.OutputLayer)) return L.T("v.outlayer");
            if (!s.DrawContour && !s.DrawHatch) return L.T("v.nothing");
            return null;
        }

        /// <summary>Asks for the default floors; updates both the saved and the working settings.</summary>
        static bool AskFloors(Editor ed, ShadowSettings saved, ShadowSettings work)
        {
            var o = new PromptDoubleOptions(L.T("fs.floors"))
            {
                DefaultValue = work.Floors,
                UseDefaultValue = true,
                AllowNegative = false,
                AllowZero = false
            };
            PromptDoubleResult r = ed.GetDouble(o);
            if (r.Status != PromptStatus.OK || r.Value > 300) return false;
            saved.Floors = work.Floors = r.Value;
            return true;
        }

        static void ReportLabels(Editor ed, ShadowSettings s, Input input)
        {
            int total = input.Buildings.Count;
            int missing = input.Labeled.Count(x => !x);
            if (missing == 0) Msg(ed, "fs.labels.all", total);
            else if (missing == total) Msg(ed, "fs.labels.none", s.Floors, s.FixedHeightM);
            else Msg(ed, "fs.labels.some", total - missing, total, missing, s.Floors, s.FixedHeightM);
        }

        // ================================================================== preview jig

        /// <summary>
        /// Draws the shadows while the cursor moves. Each building's shadow is drawn on its own (no global
        /// union) to keep dragging smooth; the union and the cut-outs are done once, after the click.
        /// </summary>
        class FastShadowJig : DrawJig
        {
            const int FillLimit = 600;       // above this, only outlines are drawn while dragging

            readonly Point3d _base;
            readonly Input _input;
            readonly ShadowSettings _s;
            readonly PathsD[] _footprints;
            readonly bool _partial;
            readonly double _textHeight;
            readonly short _color;
            Point3d _cur;
            bool _hasPoint;

            public FastShadowJig(Point3d basePoint, Input input, ShadowSettings s)
            {
                _base = basePoint;
                _cur = basePoint;
                _input = input;
                _s = s;
                _footprints = input.Buildings.Select(SafeFootprint).ToArray();
                _partial = input.Labeled.Any(x => x) && input.Labeled.Any(x => !x);
                _color = s.ColorIndex >= 1 && s.ColorIndex <= 255 ? s.ColorIndex : (short)8;
                double viewSize = 100;
                try { viewSize = Convert.ToDouble(Autodesk.AutoCAD.ApplicationServices.Core.Application.GetSystemVariable("VIEWSIZE")); } catch { }
                _textHeight = viewSize / 60.0;
            }

            static PathsD SafeFootprint(Building b)
            {
                try { return ShadowGeometry.Footprint(b); } catch { return new PathsD(); }
            }

            /// <summary>The tallest building that takes the new sun (neighbours keep their own).</summary>
            double TallestHeight()
            {
                var heights = _input.Buildings.Where(b => b.DirectionOverride == null).Select(b => b.HeightM).ToList();
                if (heights.Count == 0) heights = _input.Buildings.Select(b => b.HeightM).ToList();
                return heights.Count == 0 ? 1 : Math.Max(0.01, heights.Max());
            }

            public bool TryGetDirection(out ShadowDirection dir, out double hMax, out double length)
            {
                hMax = TallestHeight();
                Vector3d v = _cur - _base;
                length = Math.Sqrt(v.X * v.X + v.Y * v.Y);
                dir = default;
                if (!_hasPoint || length < 1e-9) return false;
                double hUnits = hMax * _s.UnitsPerMeter;
                dir = new ShadowDirection
                {
                    DirectionDeg = (Math.Atan2(v.Y, v.X) * 180 / Math.PI + 360) % 360,
                    AltitudeDeg = Math.Atan2(hUnits, length) * 180 / Math.PI
                };
                return true;
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                var o = new JigPromptPointOptions(L.T("fs.p2"))
                {
                    BasePoint = _base,
                    UseBasePoint = true,
                    Cursor = CursorType.RubberBand,
                    AppendKeywordsToMessage = true,
                    UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NoZeroResponseAccepted
                };
                o.Keywords.Add("Floors", L.T("fs.kw.floors"), L.T("fs.kw.floors"));
                PromptPointResult r = prompts.AcquirePoint(o);
                if (r.Status == PromptStatus.Keyword) return SamplerStatus.OK;
                if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;
                if (_hasPoint && r.Value.DistanceTo(_cur) < 1e-9) return SamplerStatus.NoChange;
                _cur = r.Value;
                _hasPoint = true;
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw wd)
            {
                try { Draw(wd); } catch { /* never break the drag on a preview error */ }
                return true;
            }

            void Draw(WorldDraw wd)
            {
                if (!TryGetDirection(out ShadowDirection dir, out double hMax, out double length)) return;
                SubEntityTraits t = wd.SubEntityTraits;
                bool fill = _input.Buildings.Count <= FillLimit;

                for (int i = 0; i < _input.Buildings.Count; i++)
                {
                    Building b = _input.Buildings[i];
                    if (_footprints[i].Count == 0) continue;
                    (b.DirectionOverride ?? dir).Offset(b.HeightM, _s.UnitsPerMeter, out double dx, out double dy);
                    PathsD shadow = ShadowGeometry.Subtract(ShadowGeometry.BuildingShadow(b, dx, dy), _footprints[i]);

                    t.Color = _color;
                    if (fill)
                    {
                        t.FillType = FillType.FillAlways;
                        t.Transparency = new Transparency((byte)110);
                        foreach (PathD p in shadow) wd.Geometry.Polygon(Points(p, false));
                        t.Transparency = new Transparency((byte)255);
                    }
                    t.FillType = FillType.FillNever;
                    foreach (PathD p in shadow) wd.Geometry.Polyline(Points(p, true), Vector3d.ZAxis, IntPtr.Zero);

                    // Buildings without a label (when others have one) — highlighted in red
                    if (_partial && !_input.Labeled[i])
                    {
                        t.Color = 1;
                        foreach (PathD p in _footprints[i]) wd.Geometry.Polyline(Points(p, true), Vector3d.ZAxis, IntPtr.Zero);
                    }
                }

                // Readout next to the cursor
                t.Color = 7;
                string info = L.F("fs.info", hMax, length / _s.UnitsPerMeter, dir.AltitudeDeg);
                var at = new Point3d(_cur.X + _textHeight, _cur.Y + _textHeight, _cur.Z);
                wd.Geometry.Text(at, Vector3d.ZAxis, Vector3d.XAxis, _textHeight, 1.0, 0.0, info);
            }

            static Point3dCollection Points(PathD p, bool close)
            {
                var pts = new Point3dCollection();
                foreach (PointD q in p) pts.Add(new Point3d(q.x, q.y, 0));
                if (close && p.Count > 0) pts.Add(new Point3d(p[0].x, p[0].y, 0));
                return pts;
            }
        }
    }
}
