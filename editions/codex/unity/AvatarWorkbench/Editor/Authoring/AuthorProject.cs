using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring
{
    public sealed class AuthorProject : ScriptableObject
    {
        [HideInInspector] public int schemaVersion = 1;
        [HideInInspector] public string productId;
        public string productName;
        public GameObject sourceOutfit, sourceBody;
        public bool managedToggle;
        [Tooltip("已核对本商品、转换工具和 Profile 的实际发行许可。")] public bool distributionRightsConfirmed;
        public List<AuthorTarget> targets = new List<AuthorTarget>();
        [Tooltip("逐个确认可分发的衣装资产。")] public List<Object> includedAssets = new List<Object>();
        [Tooltip("只用于本机验证的衣装资产。产生的包会标记为本地测试。")] public List<Object> localTestAssets = new List<Object>();
        [Tooltip("由买家另行安装的资产。")] public List<Object> externalAssets = new List<Object>();
        [Tooltip("买家应安装的 UPM / VPM 包标识。")] public List<string> externalPackages = new List<string>();
    }

    [Serializable] public sealed class AuthorTarget
    {
        public string id;
        public GameObject body;
        [Tooltip("与两份官方 Profile 中的本体名称对应。")] public string sourceProfileName, targetProfileName;
        public TextAsset reverseProfile, forwardProfile;
        public string conversionOptions;
        public GameObject converted;
        [HideInInspector] public string convertedFor, waitingJob, waitingFor;
        [HideInInspector] public long waitingSinceUtc, waitingReviewStartedUtc, waitingCheckMs;
        [HideInInspector] public GameObject reviewConverted;
        [HideInInspector] public string reviewConvertedFor;
        [HideInInspector] public long reviewOfficialRunMs, reviewOfficialWaitMs, reviewStartedUtc, reviewCheckMs;
        public AuthorPatchSet patches = new AuthorPatchSet();
    }

    [Serializable] public sealed class AuthorPatchSet
    {
        public string targetId, baselineVersion;
        public List<PropertyPatch> entries = new List<PropertyPatch>();
        public List<string> resolutions = new List<string>();
    }

    public enum PatchKind { Position, Rotation, Scale, BlendShape, MaterialSlot, MaterialColor, MenuLabel, MenuDefault }
    [Serializable] public sealed class PropertyPatch
    {
        public string path, identity, structure, field, oldValue, authorValue;
        public string sourceMaterialId, colorProperty, conversionBinding;
        public PatchKind kind;
        public string Key => path + "|" + kind + "|" + field;
    }

    [Serializable] public sealed class AuthorBuildManifest
    {
        public string productId, targetId, generator, input, output, baseline, finalPath, previous, route;
        public string[] assetMap, upgradeChanges;
        public AuthorMeshCopySet convertedMeshes;
        public string state, publishedReviewKey;
    }

    [Serializable] public sealed class VerificationRecord
    {
        public string input, output, layer, useCase, status, evidence;
    }

    public enum BuildState { Queued, Generating, Ready, Reused, NeedsManualStep, NeedsReview, Cancelled, Failed, AwaitingCommit }
    public sealed class BuildJob
    {
        public string id, issue, input;
        public AuthorProject project;
        public AuthorTarget target;
        public BuildState state;
        public bool cancelRequested;
        public float progress;
        public long checkMs, officialWaitMs, officialRunMs, replayMs, saveMs;
        internal bool reviewOnly, fastMaterialRequested, forceOfficial;
        internal string fastMaterialStamp, fastMaterialFallback;
        internal int reusedStandaloneMeshes;
        internal long startedUtc = DateTime.UtcNow.Ticks;
        internal long ElapsedMs => Math.Max(0,(DateTime.UtcNow.Ticks-startedUtc)/TimeSpan.TicksPerMillisecond);
        internal AuthorUpdateReport approval;
        internal AuthorObjectToggleBindings toggleBindings;
        public bool Good => state == BuildState.Ready || state == BuildState.Reused;
    }
}
