using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>A placement or rendering problem a player would notice, with the move or change that fixes it.</summary>
    public sealed class SceneIssue
    {
        public string Check;      // one of SceneQuality.Checks
        public string Severity;   // error, warning, info
        public GameObject Object; // what a fix changes
        public GameObject Other;  // the object it clashes with, if any
        public string Text;
        public bool Fixable;
        public Vector3 Move;      // zfighting, floating, sunken, overlap
        public float Near;        // camera
    }

    /// <summary>
    /// Scene checks: surfaces in the same plane (z-fighting), objects floating or sunk deep, objects passing through each other,
    /// mirrored/skewed/extreme scale, camera clip planes and far-from-origin precision, floors and large objects without
    /// colliders. Edit mode, loaded scenes only. The agent's own changes are checked after each tool (SceneChangeTracker);
    /// the whole scene by check_scene and project_doctor. Which checks run is a project setting (AI Agent settings › Scene quality).
    /// </summary>
    public static class SceneQuality
    {
        public static readonly string[] Checks = { "zfighting", "floating", "sunken", "overlap", "scale", "camera", "colliders" };
        public static readonly string[] FixableChecks = { "zfighting", "floating", "sunken", "overlap", "camera", "colliders" };
        /// <summary>Fixes the "fix the safe ones without asking" setting may apply to the user's objects.</summary>
        public static readonly string[] SafeFixes = { "zfighting", "floating" };

        const float Gap = 0.02f;              // more than this under an object counts as floating
        const float PlaneTolerance = 0.003f;  // surfaces closer than this fight for the same pixels
        const float MinPlaneArea = 0.02f;     // flat parts smaller than this are ignored
        const float MinOverlapArea = 0.005f;
        const float ZOffset = 0.01f;          // how far a z-fighting fix lifts the smaller surface
        const int MaxTrianglesPerMesh = 60000;
        const float FarFromOrigin = 5000f;
        const float PropSize = 3f;            // objects smaller than this (largest side) count as props for overlaps

        public static List<string> EnabledChecks(InstructionsDoc doc = null)
        {
            doc = doc ?? ProjectDocs.LoadInstructions();
            return Checks.Where(c => doc.IsOn("scene-" + c)).ToList();
        }

        // ── Scene contents ──────────────────────────────────────────────────────────────

        sealed class FacePlane
        {
            public Vector3 Normal, U, V;
            public float D, Area, MinU = float.MaxValue, MaxU = float.MinValue, MinV = float.MaxValue, MaxV = float.MinValue;
        }

        sealed class Item
        {
            public Renderer Renderer;
            public GameObject Go;
            public GameObject Unit;
            public Bounds Bounds;
            public bool Opaque, Skinned, Target, Solid;
            public List<FacePlane> Planes;
        }

        sealed class Unit
        {
            public GameObject Go;
            public Bounds Bounds;
            public readonly List<Item> Items = new List<Item>();
            public readonly HashSet<Collider> Colliders = new HashSet<Collider>();
            public bool Target, Skinned, Dynamic, TriggerOnly, Opaque;
        }

        static IEnumerable<GameObject> SceneRoots()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects()) yield return root;
            }
        }

        const float MaxUnitSize = 20f;        // a prefab bigger than this (a whole level or building) is checked part by part

        /// <summary>The object a fix moves: the nearest prefab instance a part belongs to, else the object itself.</summary>
        static GameObject UnitOf(GameObject go)
        {
            var root = PrefabUtility.GetNearestPrefabInstanceRoot(go);
            return root != null ? root : go;
        }

        static bool InTargets(GameObject go, HashSet<GameObject> targets)
        {
            if (targets == null) return true;
            for (var t = go.transform; t != null; t = t.parent)
                if (targets.Contains(t.gameObject)) return true;
            return false;
        }

        static bool Skip(Renderer r)
        {
            if (!r.enabled || !r.gameObject.activeInHierarchy) return true;
            if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer || r is SpriteRenderer || r is BillboardRenderer) return true;
            if (r.GetType().Name.Contains("Tilemap")) return true;
            if (r.gameObject.CompareTag("EditorOnly") || (r.gameObject.hideFlags & HideFlags.HideInHierarchy) != 0) return true;
            if (r.GetComponentInParent<Canvas>() != null) return true;
            var lod = r.GetComponentInParent<LODGroup>();
            if (lod != null)
            {
                var lods = lod.GetLODs();
                if (lods.Length > 0 && !lods[0].renderers.Contains(r)) return true;
            }
            if (r is MeshRenderer)
            {
                var filter = r.GetComponent<MeshFilter>();
                return filter == null || filter.sharedMesh == null;
            }
            if (r is SkinnedMeshRenderer skinned) return skinned.sharedMesh == null;
            return true;
        }

        static bool IsOpaque(Renderer r) => r.sharedMaterials.All(m => m == null || (m.renderQueue < 2500 && !m.shader.name.Contains("Decal")));

        /// <summary>Plants, water and sky: nobody expects to bump into them.</summary>
        static bool IsNonSolid(Renderer r) => r.sharedMaterials.Any(m => m != null && m.shader != null &&
            new[] { "Leaf", "Leaves", "Foliage", "Grass", "Tree", "Nature", "SpeedTree", "Vegetation", "Water", "Sky", "Cloud" }.Any(w => m.shader.name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0));

        static List<Item> CollectItems(HashSet<GameObject> targets)
        {
            var items = new List<Item>();
            foreach (var root in SceneRoots())
                foreach (var r in root.GetComponentsInChildren<Renderer>(false))
                {
                    if (Skip(r)) continue;
                    items.Add(new Item
                    {
                        Renderer = r, Go = r.gameObject, Unit = UnitOf(r.gameObject), Bounds = r.bounds,
                        Opaque = IsOpaque(r), Skinned = r is SkinnedMeshRenderer, Target = InTargets(r.gameObject, targets),
                    });
                }
            return items;
        }

        static List<Unit> GroupUnits(List<Item> items)
        {
            var units = new Dictionary<GameObject, Unit>();
            foreach (var item in items)
            {
                if (!units.TryGetValue(item.Unit, out var unit))
                {
                    units[item.Unit] = unit = new Unit { Go = item.Unit, Bounds = item.Bounds, Opaque = true };
                    foreach (var c in item.Unit.GetComponentsInChildren<Collider>(false)) if (c.enabled) unit.Colliders.Add(c);
                    unit.Dynamic = item.Unit.GetComponentInParent<Animator>() != null || item.Unit.GetComponentInChildren<Animator>() != null ||
                                   item.Unit.GetComponentInParent<Animation>() != null ||
                                   item.Unit.GetComponentsInChildren<Rigidbody>().Any(b => !b.isKinematic) || item.Unit.GetComponentInParent<Rigidbody>() is Rigidbody body && body != null && !body.isKinematic;
                    unit.TriggerOnly = unit.Colliders.Count > 0 && unit.Colliders.All(c => c.isTrigger);
                }
                else unit.Bounds.Encapsulate(item.Bounds);
                unit.Items.Add(item);
                unit.Target |= item.Target;
                unit.Skinned |= item.Skinned;
                unit.Opaque &= item.Opaque;
            }
            // A level or building made as one prefab is not one object: its parts are checked one by one.
            foreach (var big in units.Values.Where(u => u.Items.Count > 1 && Mathf.Max(u.Bounds.size.x, u.Bounds.size.y, u.Bounds.size.z) > MaxUnitSize).ToList())
            {
                units.Remove(big.Go);
                foreach (var item in big.Items) item.Unit = item.Go;
                foreach (var part in GroupUnits(big.Items)) units[part.Go] = part;
            }
            foreach (var unit in units.Values)
            {
                var solid = unit.Colliders.Any(c => !c.isTrigger);
                foreach (var item in unit.Items) item.Solid = solid;
            }
            return units.Values.ToList();
        }

        /// <summary>Pairs whose bounds touch (sweep along x), at least one of them a target.</summary>
        static IEnumerable<(T a, T b)> Pairs<T>(List<T> list, Func<T, Bounds> bounds, Func<T, bool> target, float margin)
        {
            var sorted = list.OrderBy(x => bounds(x).min.x).ToList();
            for (int i = 0; i < sorted.Count; i++)
            {
                var a = sorted[i];
                var ba = bounds(a);
                ba.Expand(margin * 2);
                for (int j = i + 1; j < sorted.Count; j++)
                {
                    var b = sorted[j];
                    var bb = bounds(b);
                    if (bb.min.x > ba.max.x) break;
                    if (!target(a) && !target(b)) continue;
                    if (ba.Intersects(bb)) yield return (a, b);
                }
            }
        }

        static bool Related(GameObject a, GameObject b) => a == b || a.transform.IsChildOf(b.transform) || b.transform.IsChildOf(a.transform);

        static float SupportHeightFromTerrain(Vector3 at)
        {
            float best = float.NegativeInfinity;
            foreach (var terrain in Terrain.activeTerrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                var origin = terrain.transform.position;
                var size = terrain.terrainData.size;
                if (at.x < origin.x || at.z < origin.z || at.x > origin.x + size.x || at.z > origin.z + size.z) continue;
                best = Mathf.Max(best, terrain.SampleHeight(at) + origin.y);
            }
            return best;
        }

        // ── Entry point ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// Runs the given checks on the loaded scenes. With targets, only problems that involve one of them (or their
        /// children) are reported, and a fix moves the target rather than the other object.
        /// </summary>
        public static List<SceneIssue> Run(ICollection<string> checks, HashSet<GameObject> targets = null, bool skipIgnored = true)
        {
            var issues = new List<SceneIssue>();
            if (EditorApplication.isPlayingOrWillChangePlaymode) return issues;
            Physics.SyncTransforms();
            var items = CollectItems(targets);
            var units = GroupUnits(items);
            if (checks.Contains("zfighting")) CheckZFighting(items, targets != null, issues);
            if (checks.Contains("floating")) CheckFloating(units, items, issues);
            if (checks.Contains("sunken")) CheckSunken(units, issues);
            if (checks.Contains("overlap")) CheckOverlap(units, targets != null, issues);
            if (checks.Contains("scale")) CheckScale(units, targets, issues);
            if (checks.Contains("camera")) CheckCamera(items, targets, issues);
            if (checks.Contains("colliders")) CheckColliders(units, issues);
            if (skipIgnored) issues.RemoveAll(i => SceneCheckIgnores.IsIgnored(i.Object, i.Check) || (i.Other != null && SceneCheckIgnores.IsIgnored(i.Other, i.Check)));
            var order = new[] { "error", "warning", "info" };
            return issues.OrderBy(i => Array.IndexOf(order, i.Severity)).ThenBy(i => Array.IndexOf(Checks, i.Check)).ToList();
        }

        // ── Z-fighting ──────────────────────────────────────────────────────────────────

        static List<FacePlane> PlanesOf(Item item)
        {
            if (item.Planes != null) return item.Planes;
            item.Planes = new List<FacePlane>();
            if (item.Skinned || !item.Opaque) return item.Planes;
            var filter = item.Go.GetComponent<MeshFilter>();
            var mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null) return item.Planes;
            Vector3[] vertices;
            int[] triangles;
            try
            {
                vertices = mesh.vertices;
                triangles = mesh.triangles;
            }
            catch (Exception) { return item.Planes; }
            if (vertices == null || vertices.Length == 0 || triangles == null || triangles.Length / 3 > MaxTrianglesPerMesh) return item.Planes;

            var matrix = item.Go.transform.localToWorldMatrix;
            bool mirrored = matrix.determinant < 0;
            var world = new Vector3[vertices.Length];
            for (int i = 0; i < vertices.Length; i++) world[i] = matrix.MultiplyPoint3x4(vertices[i]);
            var groups = new Dictionary<(int, int, int, int), FacePlane>();
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                var a = world[triangles[t]];
                var b = world[triangles[t + 1]];
                var c = world[triangles[t + 2]];
                var cross = Vector3.Cross(b - a, c - a);
                var length = cross.magnitude;
                if (length < 1e-8f) continue;
                var normal = cross / length;
                if (mirrored) normal = -normal;
                var d = Vector3.Dot(normal, a);
                var key = ((int)Mathf.Round(normal.x * 200), (int)Mathf.Round(normal.y * 200), (int)Mathf.Round(normal.z * 200), (int)Mathf.Round(d / PlaneTolerance));
                if (!groups.TryGetValue(key, out var plane))
                {
                    var u = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                    groups[key] = plane = new FacePlane { Normal = normal, D = d, U = u, V = Vector3.Cross(normal, u) };
                }
                plane.Area += length * 0.5f;
                Extend(plane, a);
                Extend(plane, b);
                Extend(plane, c);
            }
            item.Planes = groups.Values.Where(p => p.Area >= MinPlaneArea).ToList();
            return item.Planes;
        }

        static void Extend(FacePlane plane, Vector3 point)
        {
            var u = Vector3.Dot(point, plane.U);
            var v = Vector3.Dot(point, plane.V);
            plane.MinU = Mathf.Min(plane.MinU, u);
            plane.MaxU = Mathf.Max(plane.MaxU, u);
            plane.MinV = Mathf.Min(plane.MinV, v);
            plane.MaxV = Mathf.Max(plane.MaxV, v);
        }

        static bool SameMesh(Item a, Item b)
        {
            var fa = a.Go.GetComponent<MeshFilter>();
            var fb = b.Go.GetComponent<MeshFilter>();
            if (fa == null || fb == null || fa.sharedMesh != fb.sharedMesh) return false;
            var ta = a.Go.transform;
            var tb = b.Go.transform;
            return (ta.position - tb.position).sqrMagnitude < 1e-6f && Quaternion.Angle(ta.rotation, tb.rotation) < 0.1f && (ta.lossyScale - tb.lossyScale).sqrMagnitude < 1e-6f;
        }

        static void CheckZFighting(List<Item> items, bool ownChanges, List<SceneIssue> issues)
        {
            var reported = new HashSet<(GameObject, GameObject)>();
            foreach (var (a, b) in Pairs(items, i => i.Bounds, i => i.Target, PlaneTolerance))
            {
                if (!a.Opaque || !b.Opaque || a.Skinned || b.Skinned || a.Go == b.Go) continue;
                if (a.Unit == b.Unit && a.Unit.GetComponent<LODGroup>() != null) continue;
                var key = (a.Unit, b.Unit);
                if (reported.Contains(key) || reported.Contains((b.Unit, a.Unit))) continue;
                if (SameMesh(a, b))
                {
                    reported.Add(key);
                    var copy = Mover(a, b, 0, 0, ownChanges);
                    issues.Add(new SceneIssue
                    {
                        Check = "zfighting", Severity = "error", Object = copy.Unit, Other = (copy == a ? b : a).Unit,
                        Text = $"{ObjectResolver.Describe(a.Go)} and {ObjectResolver.Describe(b.Go)} are exact duplicates in the same place (same mesh): they flicker; delete one",
                    });
                    continue;
                }
                FacePlane bestA = null, bestB = null;
                float bestOverlap = 0;
                foreach (var pa in PlanesOf(a))
                    foreach (var pb in PlanesOf(b))
                    {
                        if (Vector3.Dot(pa.Normal, pb.Normal) < 0.9995f || Mathf.Abs(pa.D - pb.D) > PlaneTolerance) continue;
                        // Two bottoms resting on the same ground are hidden by it (a table through a wall: that is an overlap).
                        if (pa.Normal.y < -0.9f && Mathf.Abs(-pa.D - a.Bounds.min.y) < PlaneTolerance && Mathf.Abs(-pb.D - b.Bounds.min.y) < PlaneTolerance) continue;
                        var overlapU = Mathf.Min(pa.MaxU, pb.MaxU) - Mathf.Max(pa.MinU, pb.MinU);
                        var overlapV = Mathf.Min(pa.MaxV, pb.MaxV) - Mathf.Max(pa.MinV, pb.MinV);
                        if (overlapU <= 0 || overlapV <= 0) continue;
                        var overlap = overlapU * overlapV;
                        if (overlap > bestOverlap) { bestOverlap = overlap; bestA = pa; bestB = pb; }
                    }
                if (bestA == null || bestOverlap < MinOverlapArea) continue;
                reported.Add(key);
                var mover = Mover(a, b, bestA.Area, bestB.Area, ownChanges);
                var still = mover == a ? b : a;
                var normal = (mover == a ? bestA : bestB).Normal;
                issues.Add(new SceneIssue
                {
                    Check = "zfighting", Severity = "error", Object = mover.Unit, Other = still.Unit, Fixable = true, Move = normal * ZOffset,
                    Text = $"{ObjectResolver.Describe(mover.Go)} has a surface in the same plane as {ObjectResolver.Describe(still.Go)} " +
                           $"({Mathf.Abs(bestA.D - bestB.D) * 1000:0.#} mm apart, {bestOverlap:0.##} m² overlap): it flickers; move it {ZOffset * 100:0} cm along {Direction(normal)}",
                });
            }
        }

        /// <summary>Which of two clashing objects a fix moves: the agent's own one, else the smaller surface.</summary>
        static Item Mover(Item a, Item b, float areaA, float areaB, bool ownChanges)
        {
            if (ownChanges && a.Target != b.Target) return a.Target ? a : b;
            if (Mathf.Abs(areaA - areaB) > 1e-4f) return areaA < areaB ? a : b;
            return a.Bounds.size.sqrMagnitude <= b.Bounds.size.sqrMagnitude ? a : b;
        }

        static string Direction(Vector3 v)
        {
            if (v.y > 0.9f) return "up";
            if (v.y < -0.9f) return "down";
            return $"({v.x:0.##}, {v.y:0.##}, {v.z:0.##})";
        }

        // ── Floating and sunken ─────────────────────────────────────────────────────────

        static bool Own(Collider c, Unit unit) => unit.Colliders.Contains(c) || c.transform.IsChildOf(unit.Go.transform);

        static bool Grounded(Unit unit) => !unit.Skinned && !unit.Dynamic && !unit.TriggerOnly && unit.Bounds.size.magnitude >= 0.05f;

        static void CheckFloating(List<Unit> units, List<Item> items, List<SceneIssue> issues)
        {
            foreach (var unit in units.Where(u => u.Target && Grounded(u)))
            {
                var bounds = unit.Bounds;
                var near = bounds;
                near.Expand(Gap * 2);
                // Touching anything (a wall it hangs on, a shelf, a ceiling) counts as held.
                // Boxes only for objects without colliders (colliders are tested exactly below), and not boxes that hold it
                // whole: a room or a hilly ground mesh has a box around everything in it.
                if (items.Any(i => !i.Solid && i.Unit != unit.Go && !Related(i.Go, unit.Go) && i.Bounds.Intersects(near) &&
                                   !(i.Bounds.Contains(near.min) && i.Bounds.Contains(near.max)))) continue;
                if (Physics.OverlapBox(near.center, near.extents, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore).Any(c => !Own(c, unit))) continue;
                var terrain = SupportHeightFromTerrain(bounds.center);
                if (terrain > float.NegativeInfinity && terrain >= bounds.min.y - Gap) continue;

                // What is under it: colliders under the footprint, terrain, other objects' boxes.
                float support = terrain;
                var half = new Vector3(Mathf.Max(bounds.extents.x * 0.9f, 0.005f), 0.005f, Mathf.Max(bounds.extents.z * 0.9f, 0.005f));
                var start = new Vector3(bounds.center.x, bounds.min.y + 0.01f, bounds.center.z);
                foreach (var hit in Physics.BoxCastAll(start, half, Vector3.down, Quaternion.identity, 500f, ~0, QueryTriggerInteraction.Ignore))
                    if (!Own(hit.collider, unit) && hit.distance > 0) support = Mathf.Max(support, start.y - half.y - hit.distance);
                foreach (var other in items)
                {
                    if (other.Unit == unit.Go || other.Bounds.max.y > bounds.min.y) continue;
                    if (other.Bounds.max.x < bounds.min.x || other.Bounds.min.x > bounds.max.x || other.Bounds.max.z < bounds.min.z || other.Bounds.min.z > bounds.max.z) continue;
                    if (!other.Solid) support = Mathf.Max(support, other.Bounds.max.y);
                }
                var gap = bounds.min.y - support;
                if (gap <= Gap) continue;
                issues.Add(float.IsNegativeInfinity(support)
                    ? new SceneIssue { Check = "floating", Severity = "error", Object = unit.Go, Text = $"{ObjectResolver.Describe(unit.Go)} floats with nothing under it" }
                    : new SceneIssue
                    {
                        Check = "floating", Severity = "error", Object = unit.Go, Fixable = true, Move = Vector3.down * gap,
                        Text = $"{ObjectResolver.Describe(unit.Go)} floats {Meters(gap)} above what is under it; lower it by {Meters(gap)}",
                    });
            }
        }

        static void CheckSunken(List<Unit> units, List<SceneIssue> issues)
        {
            foreach (var unit in units.Where(u => u.Target && Grounded(u)))
            {
                var b = unit.Bounds;
                var height = b.size.y;
                if (height < 0.02f || height < 0.1f * Mathf.Min(b.size.x, b.size.z)) continue; // floors and slabs sit in the ground on purpose
                var inside = b;
                inside.Expand(0.02f);
                var depths = new List<float>();
                foreach (var (fx, fz) in new[] { (0f, 0f), (-0.35f, -0.35f), (0.35f, -0.35f), (-0.35f, 0.35f), (0.35f, 0.35f) })
                {
                    var x = b.center.x + fx * b.size.x;
                    var z = b.center.z + fz * b.size.z;
                    float surface = float.NegativeInfinity;
                    var from = new Vector3(x, b.max.y + 0.01f, z);
                    foreach (var hit in Physics.RaycastAll(from, Vector3.down, height + 0.02f, ~0, QueryTriggerInteraction.Ignore))
                    {
                        if (Own(hit.collider, unit)) continue;
                        var hb = hit.collider.bounds;
                        if (inside.Contains(hb.min) && inside.Contains(hb.max)) continue; // things on its shelves or inside it, not under it
                        surface = Mathf.Max(surface, hit.point.y);
                    }
                    surface = Mathf.Max(surface, SupportHeightFromTerrain(new Vector3(x, 0, z)));
                    if (surface > float.NegativeInfinity && surface < b.max.y) depths.Add(surface - b.min.y);
                }
                if (depths.Count < 3) continue;
                depths.Sort();
                var depth = depths[depths.Count / 2];
                if (depth <= Mathf.Max(0.05f, 0.25f * height)) continue;
                issues.Add(new SceneIssue
                {
                    Check = "sunken", Severity = "warning", Object = unit.Go, Fixable = true, Move = Vector3.up * depth,
                    Text = $"{ObjectResolver.Describe(unit.Go)} is sunk {Meters(depth)} ({depth / height:P0} of its height) into what it stands on; raise it by {Meters(depth)} unless that is intended",
                });
            }
        }

        // ── Overlaps ────────────────────────────────────────────────────────────────────

        static bool CanPenetrate(Collider c) =>
            c.enabled && !c.isTrigger && !(c is TerrainCollider) && !(c is WheelCollider);

        static bool NonConvexMesh(Collider c) => c is MeshCollider m && !m.convex;

        static void CheckOverlap(List<Unit> units, bool ownChanges, List<SceneIssue> issues)
        {
            var solid = units.Where(u => u.Colliders.Any(CanPenetrate)).ToList();
            foreach (var (a, b) in Pairs(solid, u => u.Bounds, u => u.Target, 0f))
            {
                if (Related(a.Go, b.Go)) continue;
                if (a.Items.Count == 1 && b.Items.Count == 1 && SameMesh(a.Items[0], b.Items[0])) continue; // reported as duplicates
                var maxA = Mathf.Max(a.Bounds.size.x, a.Bounds.size.y, a.Bounds.size.z);
                var maxB = Mathf.Max(b.Bounds.size.x, b.Bounds.size.y, b.Bounds.size.z);
                if (maxA >= PropSize && maxB >= PropSize) continue; // walls, floors and kit pieces overlap at their joints
                float best = 0;
                Vector3 bestDirection = Vector3.zero;
                foreach (var ca in a.Colliders.Where(CanPenetrate))
                    foreach (var cb in b.Colliders.Where(CanPenetrate))
                    {
                        if (NonConvexMesh(ca) && NonConvexMesh(cb)) continue;
                        if (!ca.bounds.Intersects(cb.bounds)) continue;
                        if (Physics.ComputePenetration(ca, ca.transform.position, ca.transform.rotation, cb, cb.transform.position, cb.transform.rotation, out var direction, out var distance)
                            && distance > best) { best = distance; bestDirection = direction; }
                    }
                if (best <= 0 || Mathf.Abs(bestDirection.y) > 0.7f) continue; // resting on or sunk into: the floating/sunken checks
                var smallest = Mathf.Min(MinSide(a.Bounds), MinSide(b.Bounds));
                if (best <= Mathf.Max(0.03f, 0.1f * smallest)) continue;
                // Move the agent's own object, else the smaller one (a prop out of a wall, not the wall).
                bool moveA = ownChanges && a.Target != b.Target ? a.Target : maxA <= maxB;
                var mover = moveA ? a : b;
                var still = moveA ? b : a;
                var move = (moveA ? bestDirection : -bestDirection) * (best + 0.002f);
                issues.Add(new SceneIssue
                {
                    Check = "overlap", Severity = "warning", Object = mover.Go, Other = still.Go, Fixable = true, Move = move,
                    Text = $"{ObjectResolver.Describe(mover.Go)} passes {Meters(best)} into {ObjectResolver.Describe(still.Go)}; move it {Meters(best)} along {Direction(move.normalized)}",
                });
            }
        }

        static float MinSide(Bounds b) => Mathf.Min(b.size.x, Mathf.Min(b.size.y, b.size.z));

        // ── Scale ───────────────────────────────────────────────────────────────────────

        static void CheckScale(List<Unit> units, HashSet<GameObject> targets, List<SceneIssue> issues)
        {
            var seen = new HashSet<Transform>();
            foreach (var root in SceneRoots())
                foreach (var t in root.GetComponentsInChildren<Transform>(false))
                {
                    if (!InTargets(t.gameObject, targets) || !seen.Add(t)) continue;
                    bool visible = t.GetComponent<Renderer>() != null || t.GetComponent<Collider>() != null;
                    var local = t.localScale;
                    var negatives = (local.x < 0 ? 1 : 0) + (local.y < 0 ? 1 : 0) + (local.z < 0 ? 1 : 0);
                    if (negatives % 2 == 1 && t.GetComponentInChildren<Renderer>() != null)
                        issues.Add(new SceneIssue
                        {
                            Check = "scale", Severity = "info", Object = t.gameObject,
                            Text = $"{ObjectResolver.Describe(t.gameObject)} is mirrored with a negative scale {ValueParser.Format(local)}: lighting, normals and colliders of its children can look wrong; mirror the model itself if they do",
                        });
                    if (visible && t.parent != null && Quaternion.Angle(t.localRotation, Quaternion.identity) > 0.5f && !RightAngles(t.localRotation))
                    {
                        var parentScale = t.parent.lossyScale;
                        var max = Mathf.Max(Mathf.Abs(parentScale.x), Mathf.Abs(parentScale.y), Mathf.Abs(parentScale.z));
                        var min = Mathf.Min(Mathf.Abs(parentScale.x), Mathf.Abs(parentScale.y), Mathf.Abs(parentScale.z));
                        if (min > 0 && max / min > 1.01f)
                            issues.Add(new SceneIssue
                            {
                                Check = "scale", Severity = "warning", Object = t.gameObject,
                                Text = $"{ObjectResolver.Describe(t.gameObject)} is rotated inside a parent with uneven scale {ValueParser.Format(parentScale)}: its mesh and collider are skewed; scale it, not the parent",
                            });
                    }
                    if (visible && new[] { local.x, local.y, local.z }.Any(v => Mathf.Abs(v) > 100f || (Mathf.Abs(v) < 0.01f && v != 0)))
                        issues.Add(new SceneIssue
                        {
                            Check = "scale", Severity = "info", Object = t.gameObject,
                            Text = $"{ObjectResolver.Describe(t.gameObject)} has an extreme scale {ValueParser.Format(local)}: the model's import Scale Factor is probably wrong (1 unit = 1 m)",
                        });
                }
            foreach (var unit in units.Where(u => u.Target))
            {
                var animator = unit.Go.GetComponentInChildren<Animator>();
                if (animator == null || !animator.isHuman) continue;
                var height = unit.Bounds.size.y;
                if (height >= 1.0f && height <= 2.5f) continue;
                issues.Add(new SceneIssue
                {
                    Check = "scale", Severity = "info", Object = unit.Go,
                    Text = $"{ObjectResolver.Describe(unit.Go)} is a humanoid {Meters(height)} tall; people are about 1.6–1.9 m (1 unit = 1 m), so it may be scaled wrong",
                });
            }
        }

        static bool RightAngles(Quaternion q)
        {
            var e = q.eulerAngles;
            return new[] { e.x, e.y, e.z }.All(a => Mathf.Abs(Mathf.DeltaAngle(a, Mathf.Round(a / 90f) * 90f)) < 0.5f);
        }

        // ── Cameras and precision ───────────────────────────────────────────────────────

        static void CheckCamera(List<Item> items, HashSet<GameObject> targets, List<SceneIssue> issues)
        {
            foreach (var root in SceneRoots())
                foreach (var camera in root.GetComponentsInChildren<Camera>(false))
                {
                    if (!camera.enabled || !InTargets(camera.gameObject, targets)) continue;
                    var near = camera.nearClipPlane;
                    var far = camera.farClipPlane;
                    if (near < 0.05f || far / Mathf.Max(near, 1e-6f) > 100000f)
                        issues.Add(new SceneIssue
                        {
                            Check = "camera", Severity = "warning", Object = camera.gameObject, Fixable = true, Near = 0.1f,
                            Text = $"{ObjectResolver.Describe(camera.gameObject)} clips from {near:0.###} to {far:0.#} m: depth precision is lost and distant surfaces flicker; set near to 0.1 (0.05 for first person) and far only as far as needed",
                        });
                }
            foreach (var item in items.Where(i => i.Target && i.Bounds.center.magnitude > FarFromOrigin).Take(3))
                issues.Add(new SceneIssue
                {
                    Check = "camera", Severity = "warning", Object = item.Unit,
                    Text = $"{ObjectResolver.Describe(item.Go)} is {item.Bounds.center.magnitude / 1000f:0.#} km from the origin: positions lose precision and things jitter there; keep the playable world within about 5 km of (0, 0, 0)",
                });
        }

        // ── Colliders ───────────────────────────────────────────────────────────────────

        static void CheckColliders(List<Unit> units, List<SceneIssue> issues)
        {
            int water = LayerMask.NameToLayer("Water");
            foreach (var unit in units.Where(u => u.Target && !u.Skinned && u.Opaque))
            {
                if (unit.Colliders.Any(c => !c.isTrigger)) continue;
                var parentCollider = unit.Go.transform.parent != null ? unit.Go.transform.parent.GetComponentInParent<Collider>() : null;
                if (parentCollider != null && !parentCollider.isTrigger && parentCollider.bounds.Intersects(unit.Bounds)) continue;
                if (unit.Items.All(i => IsNonSolid(i.Renderer) || i.Go.layer == water)) continue;
                var size = unit.Bounds.size;
                bool slab = size.y < 0.3f && size.x * size.z >= 4f;
                bool large = size.y >= 0.5f && Mathf.Max(size.x, size.z) >= 0.5f;
                if (!slab && !large) continue;
                issues.Add(new SceneIssue
                {
                    Check = "colliders", Severity = slab ? "warning" : "info", Object = unit.Go, Fixable = true,
                    Text = slab
                        ? $"{ObjectResolver.Describe(unit.Go)} is a large flat surface ({size.x:0.#} × {size.z:0.#} m) without a collider: if it is walked on, the player falls through it"
                        : $"{ObjectResolver.Describe(unit.Go)} ({Meters(size.y)} tall) has no collider: the player walks through it; add one unless it is decoration out of reach",
                });
            }
        }

        static string Meters(float m) => m < 1f ? $"{m * 100:0.#} cm" : $"{m:0.##} m";

        // ── Fixes ───────────────────────────────────────────────────────────────────────

        /// <summary>Applies one issue's fix with Undo. Returns what changed, or null when it has no fix.</summary>
        public static string Apply(SceneIssue issue)
        {
            if (!issue.Fixable || issue.Object == null) return null;
            switch (issue.Check)
            {
                case "zfighting":
                case "floating":
                case "sunken":
                case "overlap":
                {
                    var t = issue.Object.transform;
                    Undo.RecordObject(t, "Scene check fix");
                    t.position += issue.Move;
                    MarkDirty(issue.Object);
                    return $"moved {issue.Object.name} by {ValueParser.Format(issue.Move)}";
                }
                case "camera":
                {
                    var camera = issue.Object.GetComponent<Camera>();
                    if (camera == null) return null;
                    Undo.RecordObject(camera, "Scene check fix");
                    camera.nearClipPlane = issue.Near;
                    MarkDirty(issue.Object);
                    return $"{issue.Object.name}: near clip {issue.Near}";
                }
                case "colliders":
                {
                    var added = 0;
                    foreach (var r in issue.Object.GetComponentsInChildren<MeshRenderer>(false))
                    {
                        if (r.GetComponent<Collider>() != null) continue;
                        var filter = r.GetComponent<MeshFilter>();
                        if (filter == null || filter.sharedMesh == null) continue;
                        if (filter.sharedMesh.vertexCount <= 24) Undo.AddComponent<BoxCollider>(r.gameObject);
                        else Undo.AddComponent<MeshCollider>(r.gameObject);
                        added++;
                    }
                    MarkDirty(issue.Object);
                    return added > 0 ? $"{issue.Object.name}: {added} collider{(added == 1 ? "" : "s")} added" : null;
                }
            }
            return null;
        }

        static void MarkDirty(GameObject go)
        {
            if (go.scene.IsValid()) EditorSceneManager.MarkSceneDirty(go.scene);
        }

        /// <summary>Issues as lines for a tool result, fixable ones marked with the fix name.</summary>
        public static string Format(List<SceneIssue> issues, int max = 30)
        {
            var sb = new StringBuilder();
            foreach (var issue in issues.Take(max))
            {
                var mark = issue.Severity == "error" ? "✗" : issue.Severity == "warning" ? "⚠" : "ℹ";
                sb.AppendLine($"- {mark} {issue.Check}: {issue.Text}{(issue.Fixable ? $" [fix: {issue.Check}]" : "")}");
            }
            if (issues.Count > max) sb.AppendLine($"- … and {issues.Count - max} more");
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// Findings the user called intentional ("leave it"): kept with the project in AIAgent/SceneChecks.json and skipped
    /// by every scene check from then on. Objects are stored by GlobalObjectId, so they survive reloads.
    /// </summary>
    public static class SceneCheckIgnores
    {
        public const string Path = "AIAgent/SceneChecks.json";

        static JArray Load()
        {
            try { return File.Exists(Path) ? (JObject.Parse(File.ReadAllText(Path))["ignored"] as JArray ?? new JArray()) : new JArray(); }
            catch (Exception) { return new JArray(); }
        }

        static void Save(JArray ignored)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
            File.WriteAllText(Path, new JObject { ["ignored"] = ignored }.ToString());
        }

        public static int Count => Load().Count;

        /// <summary>
        /// The object's GlobalObjectId, or null when it has none yet: objects in an unsaved scene, or created since the scene
        /// was last saved, all share an empty id, so they are matched by scene and hierarchy path instead.
        /// </summary>
        static string IdOf(GameObject go)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(go);
            return id.identifierType == 0 || id.targetObjectId == 0 || id.assetGUID.Empty() ? null : id.ToString();
        }

        static string PlaceOf(GameObject go) => go.scene.path + "|" + ObjectResolver.PathOf(go);

        static bool Matches(JObject entry, string id, string place) =>
            id != null && entry.Value<string>("object") is string stored && stored.Length > 0 ? stored == id : entry.Value<string>("place") == place;

        public static bool IsIgnored(GameObject go, string check)
        {
            if (go == null) return false;
            var ignored = Load();
            if (ignored.Count == 0) return false;
            var id = IdOf(go);
            var place = PlaceOf(go);
            return ignored.OfType<JObject>().Any(e => (e.Value<string>("check") == "*" || e.Value<string>("check") == check) && Matches(e, id, place));
        }

        /// <summary>Marks the object's findings of these checks (or all, "*") as intentional.</summary>
        public static void Add(GameObject go, IEnumerable<string> checks)
        {
            var ignored = Load();
            var id = IdOf(go);
            var place = PlaceOf(go);
            foreach (var check in checks)
            {
                if (ignored.OfType<JObject>().Any(e => e.Value<string>("check") == check && Matches(e, id, place))) continue;
                ignored.Add(new JObject { ["object"] = id ?? "", ["place"] = place, ["check"] = check });
            }
            Save(ignored);
        }

        public static void Clear()
        {
            if (File.Exists(Path)) Save(new JArray());
        }
    }

    /// <summary>
    /// What a tool changed in the open scenes, found by comparing transforms before and after it ran, so the agent's own
    /// placements can be checked whatever tool made them (create_object, execute_csharp, a generator…).
    /// </summary>
    public static class SceneChangeTracker
    {
        public sealed class Snapshot
        {
            internal readonly Dictionary<GameObject, (Vector3 p, Quaternion r, Vector3 s, bool active, float near)> States =
                new Dictionary<GameObject, (Vector3, Quaternion, Vector3, bool, float)>();
            internal string Scenes;
        }

        const int MaxObjects = 100000;

        static string LoadedScenes()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded) sb.Append(scene.handle).Append(';');
            }
            return sb.ToString();
        }

        /// <summary>The state before a tool runs, or null when the agent's own changes are not checked.</summary>
        public static Snapshot Take()
        {
            try { return TakeUnsafe(); }
            catch (Exception e)
            {
                Debug.LogWarning("AI Agent scene check could not record the scene: " + e.Message);
                return null;
            }
        }

        static Snapshot TakeUnsafe()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return null;
            if (!ProjectDocs.LoadInstructions().IsOn("scene-own") || SceneQuality.EnabledChecks().Count == 0) return null;
            var snapshot = new Snapshot { Scenes = LoadedScenes() };
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    {
                        if (snapshot.States.Count >= MaxObjects) return null;
                        snapshot.States[t.gameObject] = State(t);
                    }
            }
            return snapshot;
        }

        static (Vector3, Quaternion, Vector3, bool, float) State(Transform t)
        {
            var camera = t.GetComponent<Camera>();
            return (t.position, t.rotation, t.lossyScale, t.gameObject.activeInHierarchy, camera != null ? camera.nearClipPlane : -1f);
        }

        /// <summary>Objects that are new, moved, turned, rescaled or switched on since the snapshot.</summary>
        public static HashSet<GameObject> Changed(Snapshot before)
        {
            var changed = new HashSet<GameObject>();
            if (before == null || LoadedScenes() != before.Scenes) return changed; // a scene was opened or closed: not a placement
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var t in root.GetComponentsInChildren<Transform>(false))
                    {
                        var now = State(t);
                        if (!before.States.TryGetValue(t.gameObject, out var was) ||
                            (now.Item1 - was.p).sqrMagnitude > 1e-8f || Quaternion.Angle(now.Item2, was.r) > 0.01f ||
                            (now.Item3 - was.s).sqrMagnitude > 1e-8f || (now.Item4 && !was.active) || Mathf.Abs(now.Item5 - was.near) > 1e-6f)
                            changed.Add(t.gameObject);
                    }
            }
            return changed;
        }

        /// <summary>The "Scene check" lines for a tool result about the agent's own changes since the snapshot, or "".</summary>
        public static string Report(Snapshot before)
        {
            try
            {
                var changed = Changed(before);
                if (changed.Count == 0 || changed.Count > 5000) return "";
                var issues = SceneQuality.Run(SceneQuality.EnabledChecks(), changed);
                if (issues.Count == 0) return "";
                return "\n\nScene check of your changes (fix these before you finish: check_scene fix on these objects, or move them yourself):\n" +
                       SceneQuality.Format(issues, 12);
            }
            catch (Exception e)
            {
                Debug.LogWarning("AI Agent scene check failed: " + e.Message);
                return "";
            }
        }
    }
}
