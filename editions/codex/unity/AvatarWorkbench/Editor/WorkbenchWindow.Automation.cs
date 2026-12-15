using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarWorkbench
{
    public sealed partial class WorkbenchWindow
    {
        // A narrow bridge to the same controls used by the window. It never changes
        // wardrobe parameters, asset contents, consumer leases or feedback state.
        public static string RunPreviewCommand(string json)
        {
            WorkbenchWindow window = null;
            try
            {
                var request = JObject.Parse(json);
                string project = (string)request["project"];
                if (string.IsNullOrEmpty(project) || !string.Equals(Path.GetFullPath(project).TrimEnd('/', '\\'), WorkbenchData.Project.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("PROJECT_MISMATCH: rediscover the exact Unity project.");
                var windows = Resources.FindObjectsOfTypeAll<WorkbenchWindow>();
                if (windows.Length != 1) throw new InvalidOperationException("WORKBENCH_NOT_UNIQUE: open exactly one existing workbench window.");
                window = windows[0];
                window.ReadPreviewControls();
                string action = (string)request["action"] ?? "inspect";
                if (action == "inspect") {
                    var state = window.PreviewCommandState(true);
                    string part = (string)request["root_path"];
                    if (!string.IsNullOrEmpty(part)) {
                        state["source_part"] = PreviewPart(window.target, part);
                        state["preview_part"] = window.preview?.InspectPart(part);
                    }
                    if ((bool?)request["include_fit_menu"] == true)
                        state["fit_menu"] = new JArray(window.nativeMenu.Where(c => c.Type == "Toggle" || c.Type == "RadialPuppet").Select(c => new JObject {
                            ["route"] = new JArray(c.Route), ["type"] = c.Type, ["parameter"] = c.Parameter, ["sub_parameter"] = c.SubParameter, ["value"] = c.Value }));
                    return state.ToString(Newtonsoft.Json.Formatting.None);
                }
                if (!new[] { "select", "capture", "menu", "physics", "fit_sample" }.Contains(action)) throw new ArgumentException("UNKNOWN_ACTION: inspect, select, capture, menu, physics or fit_sample.");
                window.GuardPreviewCommand(request);
                window.SelectPanel("preview"); window.Show(); window.Focus(); window.busy = window.IsBusy();
                if (action == "menu" || action == "physics" || action == "fit_sample")
                {
                    window.EnsureTrial();
                    if (action == "menu")
                    {
                        var route = request["route"]?.ToObject<string[]>() ?? Array.Empty<string>();
                        var options = window.nativeMenu.Where(c => c.Route.SequenceEqual(route)).ToArray();
                        if (options.Length != 1) throw new ArgumentException("MENU_ROUTE_NOT_UNIQUE: copy the exact route array from inspect.");
                        WorkbenchRadialPreview.ApplyControl(window.preview.Gesture, options[0], (float?)request["value"]);
                    }
                    else if (action == "physics")
                    {
                        string operation = (string)request["operation"];
                        if (operation == "sway") window.ShakePreview();
                        else if (operation == "start" || operation == "stop") {
                            if (window.preview.Gesture.PhysicsRunning != (operation == "start")) window.TogglePhysics();
                        }
                        else throw new ArgumentException("PHYSICS_OPERATION: start, sway or stop.");
                    }
                    var state = window.PreviewCommandState(false);
                    if (action == "fit_sample") state["sample"] = window.preview.FitSample(request);
                    return state.ToString(Newtonsoft.Json.Formatting.None);
                }
                if (action == "select")
                {
                    string outfit = (string)request["outfit"], pose = (string)request["pose"];
                    if (string.IsNullOrEmpty(outfit) == string.IsNullOrEmpty(pose)) throw new ArgumentException("SELECT_ONE_CONTROL: choose outfit OR pose, then allow normal Editor updates.");
                    if (pose != null) window.PreviewPose(pose);
                    else
                    {
                        var matches = window.outfitOptions.Select((c, i) => new { c, i }).Where(x => x.c.Name == outfit).ToArray();
                        if (matches.Length != 1) throw new ArgumentException("OUTFIT_NOT_UNIQUE: use an exact name from inspect.options.");
                        window.PreviewOutfit(matches[0].i);
                    }
                    var receipt = window.PreviewCommandState(false);
                    receipt["next"] = "Wait for normal Editor updates, then capture. Control submission is not visual acceptance.";
                    return receipt.ToString(Newtonsoft.Json.Formatting.None);
                }
                if (window.preview?.Gesture == null) throw new InvalidOperationException("NO_FUNCTIONAL_PREVIEW: select a pose, then an outfit first.");
                if (window.preview.Gesture.Moving) throw new InvalidOperationException("PREVIEW_SETTLING: wait for normal Editor updates; do not loop Tick synchronously.");
                return window.CaptureFitCommand(request).ToString(Newtonsoft.Json.Formatting.None);
            }
            catch (Exception e)
            {
                while (e.InnerException != null) e = e.InnerException;
                var result = new JObject { ["ok"] = false, ["error"] = e.Message };
                if (window) { try { result["state"] = window.PreviewCommandState(false); } catch { } }
                return result.ToString(Newtonsoft.Json.Formatting.None);
            }
        }

        JObject CaptureFitCommand(JObject request)
        {
            string focus = (string)request["focus"] ?? "全身", stress = (string)request["stress_pose"];
            string hidden = (string)request["diagnostic_hide_renderer"];
            if (!new[] { "全身", "头部", "上身", "鞋子" }.Contains(focus)) throw new ArgumentException("UNKNOWN_FOCUS");
            float yaw = (float?)request["yaw"] ?? 0;
            if (!(yaw >= -180 && yaw <= 180)) throw new ArgumentException("YAW_RANGE: -180 to 180 degrees.");
            var rect = new Rect(0, 0, 960, 1080);
            preview.SetFocus(focus);
            if (focus == "鞋子" && (bool?)request["foot_anchor"] == true) preview.AnchorFeet();
            preview.Yaw = yaw;
            try
            {
                preview.PrepareFitView(stress, (string)request["focus_bone"], (float?)request["distance"]);
                preview.Render(rect);
                string directory = Path.Combine(WorkbenchData.Space(BindingPath), "preview-evidence");
                Directory.CreateDirectory(directory);
                string stem = Path.Combine(directory, DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                string path = stem + ".png";
                WriteCapture(path, preview.Capture());
                var result = PreviewCommandState(true);
                result["image"] = path; result["image_sha256"] = WorkbenchData.FileHash(path);
                result["rendered_controls"] = CompactPreviewControls(preview.RenderedControls);
                result["view"] = preview.RenderedView?.DeepClone();
                result["stress_pose"] = stress; result["pose_source"] = string.IsNullOrEmpty(stress) ? "native_preview" : "render_clone_diagnostic_pose";
                if (!string.IsNullOrEmpty(hidden)) {
                    string alternate = stem + "-hidden.png";
                    WriteCapture(alternate, preview.CaptureWithoutSkin(hidden, rect));
                    result["diagnostic"] = new JObject { ["renderer_hidden"] = hidden, ["image"] = alternate,
                        ["image_sha256"] = WorkbenchData.FileHash(alternate), ["scope"] = "render_clone_only" };
                }
                result["visual_acceptance"] = "NOT_EVALUATED: inspect the original, then use the diagnostic for pixel attribution.";
                File.WriteAllText(Path.ChangeExtension(path, ".json"), result.ToString());
                return result;
            }
            finally
            {
                if (!string.IsNullOrEmpty(stress) || !string.IsNullOrEmpty(hidden)) { preview.SampleGesturePose(); preview.Render(rect); }
            }
        }

        static void WriteCapture(string path, Texture2D texture)
        {
            try { File.WriteAllBytes(path, texture.EncodeToPNG()); }
            finally { if (texture) UnityEngine.Object.DestroyImmediate(texture); }
        }

        void GuardPreviewCommand(JObject request)
        {
            if (WorkbenchData.UserEditing(BindingPath)) throw new InvalidOperationException("USER_EDITING: the user has control of this binding.");
            if (!target || !EditorUtility.IsPersistent(target)) throw new InvalidOperationException("PERSISTENT_CANDIDATE_REQUIRED: bind the exact processed candidate in the existing window.");
            string path = AssetDatabase.GetAssetPath(target), expected = (string)request["expected_asset_path"];
            if (path != expected || AssetDatabase.GetAssetDependencyHash(path).ToString() != (string)request["expected_dependency_hash"])
                throw new InvalidOperationException("CANDIDATE_CHANGED: inspect and verify the current candidate before operating it.");
            var consumer = WorkbenchData.Consumer(BindingPath);
            string session = (string)request["session"];
            if (string.IsNullOrEmpty(session) || consumer == null || (string)consumer["session"] != session || (bool?)consumer["active"] != true)
                throw new InvalidOperationException("PREVIEW_LEASE_REQUIRED: connect your own active consumer lease first.");
            if ((bool?)consumer["busy"] == true)
                throw new InvalidOperationException("PREVIEW_LEASE_BUSY: set YOUR consumer_lease to idle, retaining active ownership. busy pauses preview controls and animation.");
            if (IsBusy()) throw new InvalidOperationException("EDITOR_BUSY: wait for compilation/import/play to finish.");
            if (frozen || historical) throw new InvalidOperationException("FROZEN_OR_HISTORY: return to the live model without discarding user feedback.");
            if (!string.IsNullOrEmpty(controlsUnavailable)) throw new InvalidOperationException(controlsUnavailable);
        }

        JObject PreviewCommandState(bool geometry)
        {
            string path = target ? AssetDatabase.GetAssetPath(target) : "";
            var result = new JObject {
                ["ok"] = true, ["project"] = WorkbenchData.Project, ["binding"] = BindingPath,
                ["target"] = target ? target.name : "", ["source_kind"] = sourceKind,
                ["asset_path"] = path, ["dependency_hash"] = path == "" ? "" : AssetDatabase.GetAssetDependencyHash(path).ToString(),
                ["busy"] = IsBusy(), ["consumer"] = WorkbenchData.Consumer(BindingPath),
                ["frozen"] = frozen != null, ["historical"] = historical != null, ["visible"] = windowVisible,
                ["controls_unavailable"] = controlsUnavailable, ["scene_dirty"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty,
                ["options"] = new JArray(outfitOptions.Select(c => new JObject { ["name"] = c.Name, ["path"] = c.Path, ["parameter"] = c.Parameter, ["value"] = c.Value })),
                ["controls"] = CompactPreviewControls(preview?.Gesture?.State())
            };
            if (geometry) {
                result["source_geometry"] = PreviewGeometry(target, true);
                result["preview_geometry"] = preview?.InspectGeometry();
            }
            return result;
        }

        JObject CompactPreviewControls(JObject controls)
        {
            if (controls == null) return null;
            var result = new JObject();
            foreach (string key in new[] { "outfit", "pose", "settled", "animation_sample_time", "physics_running", "physics_simulated",
                "physics_sample_time", "physbone_chains", "physics_engine", "physics_scope", "physics_stimulus", "physics_error", "scope" })
                result[key] = controls[key]?.DeepClone();
            result["wardrobe_values"] = new JObject(outfitOptions.Select(c => c.Parameter).Distinct().Select(p => new JProperty(p, controls["parameters"]?[p]?.DeepClone())));
            return result;
        }

        internal static JObject PreviewGeometry(GameObject root, bool sources = false)
        {
            if (!root) return null;
            var skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var groups = skins.GroupBy(r => AnimationUtility.CalculateTransformPath(r.transform, root.transform).Split('/')[0]);
            var body = skins.FirstOrDefault(r => r.name == "Body_base");
            return new JObject {
                ["groups"] = new JArray(groups.Select(g => new JObject {
                    ["root"] = g.Key, ["renderers"] = g.Count(), ["visible"] = g.Count(r => r.enabled && r.gameObject.activeInHierarchy && r.sharedMesh && r.sharedMesh.vertexCount > 0),
                    ["vertices"] = g.Sum(r => r.sharedMesh ? r.sharedMesh.vertexCount : 0),
                    ["mesh_assets"] = sources ? new JArray(g.Where(r => r.sharedMesh).Select(r => AssetDatabase.GetAssetPath(r.sharedMesh)).Distinct()) : null
                })),
                ["body_shapes"] = body && body.sharedMesh ? new JArray(Enumerable.Range(0, body.sharedMesh.blendShapeCount).Where(i => new[] {"Foot", "Toe", "Lower_leg", "Knee", "Upper_leg"}.Contains(body.sharedMesh.GetBlendShapeName(i))).Select(i => new JObject { ["name"] = body.sharedMesh.GetBlendShapeName(i), ["value"] = body.GetBlendShapeWeight(i) })) : null
            };
        }

        static JObject ReadProbe(GameObject root, JObject probe)
        {
            string garment = (string)probe["renderer"], bonePath = (string)probe["bone"];
            var t = root.transform.Find(bonePath);
            var part = root.transform.Find(garment);
            var skin = part ? part.GetComponent<SkinnedMeshRenderer>() : null;
            var row = new JObject { ["renderer"] = garment, ["bone"] = bonePath, ["active"] = skin && skin.enabled && skin.gameObject.activeInHierarchy,
                ["weighted"] = false, ["chains"] = new JArray() };
            if (!skin || !skin.sharedMesh || !t) return row;
            int index = Array.IndexOf(skin.bones, t);
            if (index < 0) return row;
            var weights = skin.sharedMesh.GetAllBoneWeights();
            for (int i = 0; i < weights.Length; i++)
                if (weights[i].boneIndex == index && weights[i].weight > 0) { row["weighted"] = true; break; }
            var chains = (JArray)row["chains"];
            foreach (var component in root.GetComponentsInChildren<MonoBehaviour>(false))
            {
                if (!component || !component.isActiveAndEnabled || component.GetType().FullName != "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone") continue;
                var start = WorkbenchGesturePreview.Member(component, "rootTransform") as Transform;
                if (!start) start = component.transform;
                if (t != start && !t.IsChildOf(start)) continue;
                var ignored = WorkbenchGesturePreview.Member(component, "ignoreTransforms") as System.Collections.IEnumerable;
                if (ignored != null && ignored.Cast<Transform>().Any(x => x && (t == x || t.IsChildOf(x)))) continue;
                chains.Add(AnimationUtility.CalculateTransformPath(start, root.transform));
            }
            var q = t.localRotation; var pos = t.localPosition;
            row["local_rotation"] = new JArray(q.x, q.y, q.z, q.w);
            row["local_position"] = new JArray(pos.x, pos.y, pos.z);
            return row;
        }

        internal static JObject ReadFitSample(GameObject root, JObject request, JObject state)
        {
            var skins = new JArray();
            var bones = new JArray();
            var parameters = new JObject();
            foreach (string name in request["parameters"]?.Values<string>() ?? Enumerable.Empty<string>())
                parameters[name] = state["parameters"]?[name]?.DeepClone() ?? JValue.CreateNull();
            foreach (string path in request["renderers"]?.Values<string>() ?? Enumerable.Empty<string>())
            {
                var part = root.transform.Find(path);
                var skin = part ? part.GetComponent<SkinnedMeshRenderer>() : null;
                var row = new JObject { ["path"] = path, ["found"] = skin && skin.sharedMesh };
                if (skin && skin.sharedMesh)
                {
                    row["active"] = skin.enabled && skin.gameObject.activeInHierarchy;
                    var shapes = new JObject();
                    for (int i = 0; i < skin.sharedMesh.blendShapeCount; i++)
                        shapes[skin.sharedMesh.GetBlendShapeName(i)] = skin.GetBlendShapeWeight(i);
                    row["shapes"] = shapes;
                }
                skins.Add(row);
            }
            foreach (string path in request["bones"]?.Values<string>() ?? Enumerable.Empty<string>())
            {
                var t = root.transform.Find(path);
                var row = new JObject { ["path"] = path, ["found"] = (bool)t };
                if (t) {
                    var q = t.localRotation; var p = t.localPosition;
                    row["local_rotation"] = new JArray(q.x, q.y, q.z, q.w);
                    row["local_position"] = new JArray(p.x, p.y, p.z);
                }
                bones.Add(row);
            }
            return new JObject { ["renderers"] = skins, ["bones"] = bones, ["probe_bindings"] = new JArray((request["probes"] as JArray ?? new JArray()).OfType<JObject>().Select(probe => ReadProbe(root, probe))), ["parameters"] = parameters, ["scope"] = "temporary_native_clone" };
        }

        static JObject SharedMaterialSlot(Material material, int index)
        {
            var slot = new JObject { ["slot"] = index, ["assigned"] = material != null };
            if (!material) return slot;
            slot["material"] = material.name;
            slot["asset"] = AssetDatabase.GetAssetPath(material);
            slot["shader"] = material.shader ? material.shader.name : "";
            slot["render_queue"] = material.renderQueue;
            foreach (string key in new[] { "_Cutoff", "_AlphaMaskMode" })
                if (material.HasProperty(key)) slot[key] = material.GetFloat(key);
            foreach (string key in new[] { "_MainTex", "_AlphaMask" })
            {
                if (!material.HasProperty(key)) continue;
                var texture = material.GetTexture(key);
                slot[key] = texture ? new JObject { ["name"] = texture.name, ["asset"] = AssetDatabase.GetAssetPath(texture) } : null;
            }
            return slot;
        }

        internal static JObject PreviewPart(GameObject root, string path)
        {
            if (!root) return new JObject { ["found"] = false, ["reason"] = "preview not initialized" };
            var part = root.transform.Find(path);
            if (!part) return new JObject { ["found"] = false, ["root_path"] = path, ["reason"] = "not found under this exact source; no scene-wide fallback" };
            var body = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(s => s.name == "Body_base");
            var bodyBones = new System.Collections.Generic.HashSet<Transform>(body ? body.bones : new Transform[0]);
            var skins = part.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var meshFilters = part.GetComponentsInChildren<MeshFilter>(true).Where(m => m.GetComponent<MeshRenderer>()).ToArray();
            return new JObject { ["found"] = true, ["root_path"] = path,
                ["renderers"] = part.GetComponentsInChildren<Renderer>(true).Length, ["skinned_renderers"] = skins.Length,
                ["static_meshes"] = new JArray(meshFilters.Select(m => new JObject {
                    ["path"] = AnimationUtility.CalculateTransformPath(m.transform, root.transform),
                    ["mesh"] = m.sharedMesh ? AssetDatabase.GetAssetPath(m.sharedMesh) : "", ["vertices"] = m.sharedMesh ? m.sharedMesh.vertexCount : 0,
                    ["active"] = m.gameObject.activeInHierarchy, ["enabled"] = m.GetComponent<MeshRenderer>().enabled
                })),
                ["skins"] = new JArray(skins.Select(s => new JObject {
                    ["path"] = AnimationUtility.CalculateTransformPath(s.transform, root.transform),
                    ["active"] = s.gameObject.activeInHierarchy, ["enabled"] = s.enabled,
                    ["mesh"] = s.sharedMesh ? AssetDatabase.GetAssetPath(s.sharedMesh) : "", ["vertices"] = s.sharedMesh ? s.sharedMesh.vertexCount : 0,
                    ["submeshes"] = s.sharedMesh ? new JArray(Enumerable.Range(0, s.sharedMesh.subMeshCount)
                        .Select(i => new JObject { ["index"] = i, ["indices"] = (long)s.sharedMesh.GetIndexCount(i) })) : new JArray(),
                    ["shared_material_slots"] = new JArray(s.sharedMaterials.Select(SharedMaterialSlot)),
                    ["has_property_block"] = s.HasPropertyBlock(),
                    ["bindpose_count"] = s.sharedMesh ? s.sharedMesh.bindposeCount : 0,
                    ["bones"] = s.bones.Length, ["null_bones"] = s.bones.Count(b => !b), ["body_shared_bones"] = s.bones.Count(b => b && bodyBones.Contains(b)),
                    ["root_bone"] = s.rootBone ? AnimationUtility.CalculateTransformPath(s.rootBone, root.transform) : "",
                    ["bounds_size"] = new JArray(s.bounds.size.x, s.bounds.size.y, s.bounds.size.z)
                })) };
        }
    }
}
