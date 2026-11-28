using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using DwgShadow.Core;

namespace DwgShadow.Cad
{
    public static partial class ShadowRunner
    {
        // ================================================================== SHDUPDATE

        /// <summary>
        /// Rebuilds every DwgShadow shadow on the shadow layer after buildings or labels changed.
        /// Each building keeps the sun it was built with; its height comes from its label when it has one,
        /// otherwise it keeps its previous height. Shadows of deleted buildings disappear.
        /// </summary>
        public static void Update(Document doc, ShadowSettings s)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;
            string target = (s.OutputLayer ?? "").Trim();
            if (target.Length == 0) { ed.WriteMessage("\n" + L.T("msg.prefix") + L.T("v.outlayer")); return; }
            bool IsTarget(string l) => string.Equals(l, target, StringComparison.OrdinalIgnoreCase);

            // Labels decide the height wherever they exist.
            ShadowSettings us = s.Clone();
            us.HeightMode = HeightMode.FromText;

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                List<TaggedObject> existing = ShadowTags.Scan(tr, db, IsTarget).Where(t => t.Sources != null).ToList();
                if (existing.Count == 0) { Msg(ed, "up.none", target); return; }

                var stored = new Dictionary<ObjectId, SourceRef>();
                var all = new HashSet<ObjectId>();
                foreach (TaggedObject t in existing)
                    foreach (SourceRef r in t.Sources)
                    {
                        all.Add(r.Id);
                        if (r.HasParams) stored[r.Id] = r;
                    }
                var alive = all.Where(id => !id.IsErased && CadReader.IsContourClass(id)).ToList();
                int gone = all.Count - alive.Count;

                var plan = new Plan
                {
                    Sources = new HashSet<ObjectId>(alive),
                    Picked = new HashSet<ObjectId>(alive),   // every building takes its label, not a "kept" height
                    Stored = stored,
                    Existing = existing,
                    InitialCount = alive.Count
                };
                foreach (TaggedObject t in existing) plan.Delete.Add(t.Id);

                var w = new CadWriter(db, tr);
                int removed;
                if (alive.Count == 0)
                {
                    removed = w.Erase(plan.Delete);
                    tr.Commit();
                    Msg(ed, "up.done", 0, 0, gone);
                    Msg(ed, "msg.removed", removed);
                    ed.WriteMessage("\n");
                    return;
                }

                Input input = ReadInput(db, us, plan, false);
                if (input == null) { Msg(ed, "msg.noclosed"); return; }

                // Previous sun for everyone; previous height where there is no label.
                ShadowDirection fallback = ShadowCalc.Direction(us);
                int changed = 0;
                for (int i = 0; i < input.Buildings.Count; i++)
                {
                    Building b = input.Buildings[i];
                    if (!stored.TryGetValue(input.Contours[b.SourceIndex].Id, out SourceRef prev) || !prev.HasParams) continue;
                    if (!input.Labeled[i]) b.HeightM = prev.HeightM;
                    else if (Math.Abs(b.HeightM - prev.HeightM) > 1e-6) changed++;
                    b.DirectionOverride = new ShadowDirection { DirectionDeg = prev.DirectionDeg, AltitudeDeg = prev.AltitudeDeg };
                }
                input.DefaultHeight = 0; // unlabelled buildings keep their own height — nothing to warn about

                ShadowResult res = ShadowCalc.Compute(input.Buildings, fallback, us.UnitsPerMeter, us.SubtractFootprints);
                List<PolygonWithHoles> polys = ShadowGeometry.ToPolygons(res.Union, MinArea(us));
                List<List<int>> owners = ShadowCalc.Attribute(polys, res);

                w.EnsureLayer(target, us.ColorIndex);
                removed = w.Erase(plan.Delete);
                for (int i = 0; i < polys.Count; i++)
                    w.WritePolygon(polys[i], target, us.ColorIndex, us.DrawContour, us.DrawHatch, us, SourceRefs(input, owners[i], fallback));
                if (us.HatchToBack) w.PlaceUnderBuildings(input.Contours.Select(c => c.Id));
                tr.Commit();

                Msg(ed, "up.done", input.Buildings.Count, changed, gone);
                Msg(ed, "msg.done", input.Buildings.Count, polys.Count, target);
                Report(ed, us, new Plan { Sources = plan.Sources, InitialCount = plan.InitialCount }, input, res.Failed, w, removed);
            }
        }
    }
}
