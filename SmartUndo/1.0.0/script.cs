using System;
using System.Collections.Generic;
using UnityEngine;
using UObj = UnityEngine.Object;

namespace SmartUndo
{
    public static class Mod
    {
        const string Key = "Itsjustsamuel.SmartUndo.RewindOnUnpause.v1";
        internal static bool Rewind { get { return PlayerPrefs.GetInt(Key, 0) == 1; } }
        internal static HistoryTracker Current;

        public static void OnLoad() { SettingsRow.Attach(); }
        public static void Main()
        {
#pragma warning disable 0618
            ModAPI.Register<HistoryTracker>();
#pragma warning restore 0618
            SettingsRow.Attach();
        }

        internal static void SetRewind(bool value)
        {
            PlayerPrefs.SetInt(Key, value ? 1 : 0);
            PlayerPrefs.Save();
            if (!value && Current) Current.ForgetCheckpoint();
        }

        internal static void Warn(Exception e)
        {
            Debug.LogWarning("[SmartUndo] " + e);
        }
    }

    public sealed class SettingsRow : MonoBehaviour
    {
        SettingsGeneratorBehaviour source;
        SettingTemplateBehaviour row;
        SettingButtonBehaviour on, off;
        bool failed;

        internal static void Attach()
        {
            try
            {
                foreach (var gen in UObj.FindObjectsOfType<SettingsGeneratorBehaviour>(true))
                    if (gen && !gen.GetComponent<SettingsRow>())
                        gen.gameObject.AddComponent<SettingsRow>().source = gen;
            }
            catch (Exception e) { Mod.Warn(e); }
        }

        void LateUpdate()
        {
            if (failed || !source || !source.SettingsTabsController) return;
            var tabs = source.SettingsTabsController;
            if (tabs.Settings == null || tabs.Settings.Length == 0) return;
            if (row && Array.IndexOf(tabs.Settings, row) >= 0) return;
            try
            {
                if (!row)
                {
                    row = Instantiate(source.SettingTemplatePrefab, source.Container)
                        .GetComponent<SettingTemplateBehaviour>();
                    row.name = "SmartUndo.Rewind";
                    row.Category = SettingCategory.General;
                    row.SetTitle("SmartUndo");
                    row.SetDescription("Undo the last unpause. Restores a physics checkpoint and pauses the game.");
                    on = ButtonFor(true);
                    off = ButtonFor(false);
                    Refresh();
                }
                bool general = false;
                foreach (var item in tabs.Settings)
                    if (item && item.Category == SettingCategory.General && item.gameObject.activeSelf)
                        general = true;
                var all = new List<SettingTemplateBehaviour>(tabs.Settings);
                all.Add(row);
                tabs.Settings = all.ToArray();
                row.gameObject.SetActive(general);
            }
            catch (Exception e)
            {
                failed = true;
                if (row) Destroy(row.gameObject);
                Mod.Warn(e);
            }
        }

        SettingButtonBehaviour ButtonFor(bool value)
        {
            var b = Instantiate(source.ButtonSettingPrefab, row.ControlContainer)
                .GetComponent<SettingButtonBehaviour>();
            b.Label.text = value ? "Enabled" : "Disabled";
            b.Button.onClick.AddListener(() => { Mod.SetRewind(value); Refresh(); });
            return b;
        }

        void Refresh()
        {
            bool active = Mod.Rewind;
            on.Label.color = active ? Color.green : Color.white;
            off.Label.color = active ? Color.white : Color.green;
        }
    }

    public sealed class HistoryTracker : MonoBehaviour
    {
        const int MaxGestures = 128;
        const int MaxSavedPoses = 32768;
        readonly List<Step> steps = new List<Step>();
        SelectionController selection;
        UndoControllerBehaviour controller;
        Step checkpoint;
        Gesture pending;
        bool suppressDrag, menu, wasPaused;
        int selectedFrame = -1;
        bool prune;

        void Start()
        {
            if (Mod.Current && Mod.Current != this) { enabled = false; return; }
            Mod.Current = this;
            SettingsRow.Attach();
            controller = UObj.FindObjectOfType<UndoControllerBehaviour>();
            BindSelection();
            wasPaused = Global.main && Global.main.Paused;
        }

        void BindSelection()
        {
            if (selection == SelectionController.Main) return;
            if (selection != null) selection.SelectionChanged -= OnSelection;
            selection = SelectionController.Main;
            if (selection != null) selection.SelectionChanged += OnSelection;
        }

        void OnDestroy()
        {
            if (selection != null) selection.SelectionChanged -= OnSelection;

            if (Mod.Current == this) Mod.Current = null;
            foreach (var s in steps) s.Release();
            steps.Clear();
        }

        static PhysicalBehaviour Held(Global world)
        {
            var tools = world.ToolControllerBehaviour;
            var drag = tools ? tools.CurrentTool as DragTool : null;
            return drag ? drag.ActiveSingleSelected : null;
        }

        void OnSelection(object sender, EventArgs args)
        {
            try
            {
                var world = Global.main;
                if (!world || suppressDrag || pending != null || !InputSystem.Down("drag")
                    || !world.ToolControllerBehaviour || !(world.ToolControllerBehaviour.CurrentTool is DragTool)
                    || selection.SelectedObjects.Count == 0) return;
                selectedFrame = Time.frameCount;
                pending = new Gesture(selection, null, world.Paused);
            }
            catch (Exception e) { Mod.Warn(e); }
        }

        void Update()
        {
            if (InputSystem.Down("undo") && Global.main && controller
                && !Global.main.GetPausedMenu() && !Global.ActiveUiBlock && !DialogBox.IsAnyDialogboxOpen)
            {
                if (steps.Count != 0) Prune();
                if (pending == null) return;
                FinishGesture();
                suppressDrag = true;
            }
        }

        void LateUpdate()
        {
            var world = Global.main;
            if (!world) return;
            try
            {
                if (!controller) controller = UObj.FindObjectOfType<UndoControllerBehaviour>();
                if (!controller) return;
                BindSelection();
                if (menu != world.GetPausedMenu())
                {
                    menu = world.GetPausedMenu();
                    if (menu) SettingsRow.Attach();
                }

                if (world.Paused != wasPaused) OnPauseChanged(world.Paused);
                if (prune || (steps.Count > 0 && Time.frameCount % 30 == 0)) Prune();
                bool held = InputSystem.Held("drag");
                if (!held) suppressDrag = false;
                var item = held && !suppressDrag ? Held(world) : null;
                if (item && selection != null)
                {
                    if (pending == null) pending = new Gesture(selection, item, world.Paused);
                    pending.Confirm(item);
                }
                else if (pending != null)
                {
                    if (selectedFrame == Time.frameCount && !pending.Confirmed) pending = null;
                    else FinishGesture();
                }
            }
            catch (Exception e) { pending = null; Mod.Warn(e); }
        }

        void FinishGesture()
        {
            var g = pending;
            pending = null;
            if (g == null || !g.Confirmed) return;
            Step step = g.Finish(this);
            if (step != null) Push(step);
        }

        void OnPauseChanged(bool paused)
        {
            if (wasPaused == paused) return;
            wasPaused = paused;
            try
            {
                if (paused || !Mod.Rewind || !Global.main || !controller) return;
                FinishGesture();
                ForgetCheckpoint();
                var snapshot = new Checkpoint(Global.main);
                if (snapshot.Count == 0) return;
                checkpoint = new Step(this, snapshot);
                Push(checkpoint);
            }
            catch (Exception e) { Mod.Warn(e); ModdingApi.Notify("SmartUndo could not save this checkpoint."); }
        }

        internal void ForgetCheckpoint()
        {
            if (checkpoint == null) return;
            Remove(checkpoint);
            checkpoint = null;
            if (controller) Prune();
        }

        void Push(Step step)
        {
            if (!controller) return;
            UndoControllerBehaviour.RegisterAction(step);
            steps.Add(step);
            Prune();
        }

        void Remove(Step step)
        {
            if (controller && controller.history.Contains(step))
                UndoControllerBehaviour.DeregisterAction(step);
            step.Release();
            steps.Remove(step);
            if (step == checkpoint) checkpoint = null;
        }

        void Prune()
        {
            prune = false;
            int count = 0, poses = 0;
            var present = new HashSet<IUndoableAction>(controller.history);
            bool beforeCheckpoint = false;
            for (int i = steps.Count - 1; i >= 0; --i)
            {
                var s = steps[i];
                if (!present.Contains(s)) { Remove(s); continue; }
                if (s == checkpoint) { beforeCheckpoint = true; continue; }
                if (!s.IsValid() && !(beforeCheckpoint && s.Count > 0)) { Remove(s); continue; }
                ++count;
                poses += s.Count;
                if (count > MaxGestures || (count > 1 && poses > MaxSavedPoses)) Remove(s);
            }
        }

        internal void Consumed(Step step)
        {
            if (checkpoint == step) checkpoint = null;
            pending = null;
            suppressDrag = InputSystem.Held("drag");
            prune = true;
        }

        internal void Rebind(Transform oldRoot, Transform newRoot)
        {
            foreach (var step in steps) step.Rebind(oldRoot, newRoot);
        }
    }


    internal sealed class Gesture
    {
        readonly List<Pose> poses = new List<Pose>();
        readonly HashSet<Transform> seen = new HashSet<Transform>();
        readonly bool paused;
        public bool Confirmed { get; private set; }

        public Gesture(SelectionController selection, PhysicalBehaviour held, bool paused)
        {
            this.paused = paused;
            foreach (var body in selection.SelectedObjects) Include(body);
            if (held) Confirm(held);
        }

        void Include(PhysicalBehaviour body)
        {
            if (!body) return;
            Transform parent = paused ? body.transform : body.transform.root;
            if (!seen.Add(parent)) return;
            foreach (var p in parent.GetComponentsInChildren<PhysicalBehaviour>())
            {
                if (!p || p.isDisintegrated) continue;
                if (p.transform != parent && !seen.Add(p.transform)) continue;
                poses.Add(new Pose(p));
            }
        }

        public void Confirm(PhysicalBehaviour held)
        {
            if (Confirmed) return;
            Confirmed = true;
            Include(held);
            if (!paused)
            {
                var root = held.transform.root;
                poses.RemoveAll(p => p.Root != root);
            }
        }

        public Step Finish(HistoryTracker owner)
        {
            bool moved = false, rotated = false;
            foreach (var pose in poses)
            {
                moved |= pose.Moved;
                rotated |= pose.Rotated;
            }
            if (!moved && !rotated) return null;
            poses.RemoveAll(p => !p.Alive || (paused && !p.Moved && !p.Rotated));
            if (poses.Count == 0) return null;
            string label = rotated ? (moved ? "move and rotation" : "rotation") : "move";
            return new Step(owner, poses, label);
        }
    }

    internal sealed class Pose
    {
        public Transform Root;
        public PhysicalBehaviour Body;
        readonly string path;
        readonly Vector3 position;
        readonly Quaternion rotation;
        readonly Vector2 velocity;
        readonly float angular;
        readonly bool asleep;

        public Pose(PhysicalBehaviour body)
        {
            Body = body;
            Transform t = body.transform;
            Root = t.root;
            path = t == Root ? "" : Utils.GetHierarchyPath(t);
            position = t.position;
            rotation = t.rotation;
            var rb = body.rigidbody;
            if (rb)
            {
                velocity = rb.velocity;
                angular = rb.angularVelocity;
                asleep = rb.IsSleeping();
            }
        }

        public bool Alive { get { return Body && !Body.isDisintegrated; } }
        public bool Moved { get { return Alive && (Body.transform.position - position).sqrMagnitude > 0.00000001f; } }
        public bool Rotated { get { return Alive && Quaternion.Angle(Body.transform.rotation, rotation) > 0.01f; } }

        public void Rebind(Transform oldRoot, Transform newRoot)
        {
            if (!ReferenceEquals(Root, oldRoot)) return;
            Transform t = path.Length == 0 ? newRoot : newRoot.Find(path);
            if (!t) return;
            var replacement = t.GetComponent<PhysicalBehaviour>();
            if (replacement) { Root = newRoot; Body = replacement; }
        }

        public void Restore()
        {
            if (!Alive) return;
            Body.transform.SetPositionAndRotation(position, rotation);
            var rb = Body.rigidbody;
            if (!rb || rb.bodyType == RigidbodyType2D.Static) return;
            rb.velocity = velocity;
            rb.angularVelocity = angular;
            if (asleep) rb.Sleep();
            else rb.WakeUp();
        }

        public static void RestoreAll(List<Pose> poses)
        {
            poses.Sort((a,b) => Depth(a.Body).CompareTo(Depth(b.Body)));
            foreach (var pose in poses) pose.Restore();
            Physics2D.SyncTransforms();
        }

        static int Depth(PhysicalBehaviour body)
        {
            int n = 0;
            if (body) for (Transform t = body.transform.parent; t; t = t.parent) n++;
            return n;
        }
    }

    internal sealed class Step : IUndoableAction
    {
        HistoryTracker owner;
        List<Pose> poses;
        Checkpoint snapshot;
        readonly string label;
        public int Count { get { return poses == null ? 0 : poses.Count; } }

        public Step(HistoryTracker owner, List<Pose> poses, string label)
        {
            this.owner = owner;
            this.poses = poses;
            this.label = label;
        }

        public Step(HistoryTracker owner, Checkpoint snapshot)
        {
            this.owner = owner;
            this.snapshot = snapshot;
        }

        public bool IsValid()
        {
            if (!owner) return false;
            if (snapshot != null) return true;
            if (poses != null) foreach (var p in poses) if (p.Alive) return true;
            return false;
        }

        public bool IsRelatedTo(UObj obj) { return false; }
        public void Redo() { }

        public void Rebind(Transform oldRoot, Transform newRoot)
        {
            if (poses != null) foreach (var p in poses) p.Rebind(oldRoot, newRoot);
        }

        public void Undo()
        {
            if (!owner) return;
            try
            {
                if (snapshot != null) snapshot.Restore(owner);
                else if (IsValid())
                {
                    Pose.RestoreAll(poses);
                    ModdingApi.Notify("Undid " + label);
                }
                else ModdingApi.Notify("SmartUndo: object no longer exists.");
            }
            catch (Exception e)
            {
                Mod.Warn(e);
                ModdingApi.Notify("SmartUndo could only restore part of this step.");
            }
            finally { owner.Consumed(this); Release(); }
        }

        public void Release() { poses = null; snapshot = null; owner = null; }
    }

    internal sealed class Checkpoint
    {
        const int MaxBackups = 256;
        readonly List<Pose> poses = new List<Pose>();
        readonly List<BodyState> states = new List<BodyState>();
        readonly List<Backup> backups = new List<Backup>();
        bool partial;

        public int Count { get { return poses.Count; } }

        public Checkpoint(Global world)
        {
            var roots = new Dictionary<Transform,List<Pose>>();
            foreach (var p in world.PhysicalObjectsInWorld.ToArray())
            {
                if (!p || p.isDisintegrated || !p.gameObject.activeInHierarchy) continue;
                var root = p.transform.root;
                if (root.CompareTag("World") || root.CompareTag("Map")) continue;
                var pose = new Pose(p);
                poses.Add(pose);
                List<Pose> group;
                if (!roots.TryGetValue(root, out group))
                    roots.Add(root, group = new List<Pose>());
                group.Add(pose);
                try { states.Add(new BodyState(pose)); }
                catch (Exception e) { partial = true; Mod.Warn(e); }
            }

            foreach (var pair in roots)
            {
                if (backups.Count >= MaxBackups) break;
                try
                {
                    var root = pair.Key;
                    if (!root || !pair.Value.Exists(p => p.Body && p.Body.Deletable)) continue;
                    var save = root.GetComponent<SerialiseInstructions>();
                    if (!save || !save.OriginalSpawnableAsset || save.RelevantTransforms == null) continue;
                    if (root.GetComponentsInChildren<SerialiseInstructions>(true).Length != 1) continue;
                    var data = ObjectStateConverter.Convert(new[] { root.gameObject }, Vector3.zero);
                    if (data.Length == 1 && data[0] != null)
                        backups.Add(new Backup(root, pair.Value, data[0]));
                }
                catch (Exception e) { Mod.Warn(e); }
            }
        }

        public void Restore(HistoryTracker owner)
        {
            var world = Global.main;
            if (!world) return;
            if (!world.Paused) world.TogglePaused();
            Time.timeScale = 0f;
            int recovered = 0;
            foreach (var backup in backups)
            {
                try { if (backup.TryRecover(owner)) ++recovered; }
                catch (Exception e) { partial = true; Mod.Warn(e); }
            }
            foreach (var state in states)
            {
                try { if (!state.Restore()) partial = true; }
                catch (Exception e) { partial = true; Mod.Warn(e); }
            }
            Pose.RestoreAll(poses);
            int missing = poses.FindAll(p => !p.Alive).Count;
            string note = "SmartUndo: back to last unpause";
            if (recovered > 0) note += "  /  " + recovered + " rebuilt";
            if (missing > 0) note += "  /  " + missing + " missing parts";
            else if (partial) note += "  /  partial restore";
            ModdingApi.Notify(note);
        }
    }

    internal sealed class Backup
    {
        readonly Transform root;
        readonly GameObject original;
        readonly List<Pose> poses;
        readonly ObjectState state;
        readonly ObjectCreationAction creation;
        readonly PasteLoadAction paste;
        readonly bool transfersDebris;
        readonly Vector3 scale;

        public Backup(Transform root, List<Pose> poses, ObjectState state)
        {
            this.root = root;
            original = root.gameObject;
            this.poses = poses;
            this.state = state;
            scale = root.localScale;
            var breakable = root.GetComponent<DestroyableBehaviour>();
            transfersDebris = breakable && breakable.TransferUndoRegistry;
            IUndoableAction native;
            if (UndoControllerBehaviour.FindRelevantAction(original, out native))
            {
                creation = native as ObjectCreationAction;
                paste = native as PasteLoadAction;
                if (creation != null && creation.RelevantObjects.Count != 1) creation = null;
            }
        }

        public bool TryRecover(HistoryTracker owner)
        {
            if (root || poses.Exists(p => p.Body)) return false;
            var result = ObjectStateConverter.Convert(new[] { state }, Vector3.zero, false);
            if (result.Length != 1 || !result[0]) return false;
            var replacement = result[0];
            replacement.transform.localScale = scale;
            foreach (var pose in poses) pose.Rebind(root, replacement.transform);
            owner.Rebind(root, replacement.transform);
            if (creation != null)
            {
                var parts = new List<UObj>(creation.RelevantObjects);
                if (transfersDebris)
                {
                    creation.RelevantObjects.Clear();
                    creation.RelevantObjects.Add(replacement);
                    foreach (var obj in parts)
                    {
                        var piece = obj as GameObject;
                        if (piece && piece != replacement && !piece.GetComponent<SerialiseInstructions>())
                            UObj.Destroy(piece);
                    }
                }
                else
                {
                    creation.RelevantObjects.Remove(original);
                    creation.RelevantObjects.Add(replacement);
                }
                if (!replacement.GetComponent<DeregisterBehaviour>())
                    replacement.AddComponent<DeregisterBehaviour>();
            }
            if (paste != null)
            {
                int index = paste.RelevantObjects.FindIndex(x => ReferenceEquals(x, original));
                if (index >= 0) paste.RelevantObjects[index] = replacement;
            }
            return true;
        }
    }

    internal sealed class BodyState
    {
        readonly Pose pose;
        readonly float temperature, charge, burn, intensity;
        readonly bool burning;
        readonly LimbState limb;
        readonly Dictionary<Liquid,float> liquids;
        readonly Joint2D[] joints;

        public BodyState(Pose pose)
        {
            this.pose = pose;
            var body = pose.Body;
            temperature = body.Temperature;
            charge = body.Charge;
            burning = body.OnFire;
            burn = body.BurnProgress;
            intensity = body.BurnIntensity;
            var part = body.GetComponent<LimbBehaviour>();
            if (part) limb = new LimbState(part);
            var container = body.GetComponent<BloodContainer>();
            if (container && container.LiquidDistribution != null)
            {
                liquids = new Dictionary<Liquid,float>();
                foreach (var entry in container.LiquidDistribution)
                    liquids[entry.Key] = container.GetAmount(entry.Key);
            }
            joints = body.GetComponents<Joint2D>();
        }

        public bool Restore()
        {
            if (!pose.Alive) return false;
            var p = pose.Body;
            if (p.OnFire && !burning) p.Extinguish();
            if (!p.OnFire && burning) p.Ignite(true);
            p.BurnProgress = burn;
            p.BurnIntensity = intensity;
            p.Temperature = temperature;
            p.Charge = charge;
            if (liquids != null)
            {
                var container = p.GetComponent<BloodContainer>();
                if (container && container.LiquidDistribution != null)
                {
                    var current = new List<Liquid>(container.LiquidDistribution.Keys);
                    foreach (var key in current)
                    {
                        float target;
                        liquids.TryGetValue(key, out target);
                        float excess = container.GetAmount(key) - target;
                        if (excess > 0.00001f) container.RemoveLiquid(key, excess);
                    }
                    foreach (var entry in liquids)
                    {
                        float need = entry.Value - container.GetAmount(entry.Key);
                        if (need > 0.00001f) container.AddLiquid(entry.Key, need);
                    }
                    container.ForceRecalculateTotalLiquidAmount();
                }
            }
            if (limb != null) limb.Restore(p.GetComponent<LimbBehaviour>());
            foreach (var joint in joints) if (!joint) return false;
            return true;
        }
    }

    internal sealed class LimbState
    {
        readonly float health, numbness, bleeding, internalBleeding, flow, rot, acid;
        readonly float consciousness, shock, pain, oxygen, damageTime;
        readonly bool brainDead, brainDamaged, hasPerson;
        readonly bool broken, punctured, pumping, hasCirculation;
        readonly ushort bruises, stab, shot;
        readonly byte bleedingPoints;
        readonly int count;
        readonly Vector4[] marks;
        readonly float[] times;

        public LimbState(LimbBehaviour l)
        {
            health = l.Health;
            numbness = l.Numbness;
            broken = l.Broken;
            punctured = l.LungsPunctured;
            bruises = l.BruiseCount;
            var p = l.Person;
            if (p && l.HasBrain)
            {
                hasPerson = true;
                consciousness = p.Consciousness;
                shock = p.ShockLevel;
                pain = p.PainLevel;
                oxygen = p.OxygenLevel;
                brainDead = p.Braindead;
                brainDamaged = p.BrainDamaged;
                damageTime = p.BrainDamagedTime;
            }
            var c = l.CirculationBehaviour;
            if (c)
            {
                hasCirculation = true;
                bleeding = c.BleedingRate;
                internalBleeding = c.InternalBleedingIntensity;
                flow = c.BloodFlow;
                pumping = c.IsPump;
                bleedingPoints = c.BleedingPointCount;
                stab = c.StabWoundCount;
                shot = c.GunshotWoundCount;
            }
            var s = l.SkinMaterialHandler;
            if (!s) return;
            count = s.currentDamagePointCount;
            rot = s.RottenProgress;
            acid = s.AcidProgress;
            if (s.damagePoints != null) marks = (Vector4[])s.damagePoints.Clone();
            if (s.damagePointTimeStamps != null) times = (float[])s.damagePointTimeStamps.Clone();
        }

        public void Restore(LimbBehaviour l)
        {
            if (!l) return;
            l.Health = health;
            l.Numbness = numbness;
            l.Broken = broken;
            l.LungsPunctured = punctured;
            l.BruiseCount = bruises;
            var p = l.Person;
            if (hasPerson && p)
            {
                p.Consciousness = consciousness;
                p.ShockLevel = shock;
                p.PainLevel = pain;
                p.OxygenLevel = oxygen;
                p.Braindead = brainDead;
                p.BrainDamaged = brainDamaged;
                p.BrainDamagedTime = damageTime;
            }
            var c = l.CirculationBehaviour;
            if (hasCirculation && c)
            {
                if (bleedingPoints == 0 && c.BleedingPointCount > 0) c.HealBleeding();
                c.BleedingRate = bleeding;
                c.InternalBleedingIntensity = internalBleeding;
                c.BloodFlow = flow;
                c.IsPump = pumping;
                c.BleedingPointCount = bleedingPoints;
                c.StabWoundCount = stab;
                c.GunshotWoundCount = shot;
            }
            var s = l.SkinMaterialHandler;
            if (!s || marks == null || times == null) return;
            s.damagePoints = marks;
            s.damagePointTimeStamps = times;
            s.currentDamagePointCount = count;
            s.RottenProgress = rot;
            s.AcidProgress = acid;
            s.Sync();
        }
    }
}
