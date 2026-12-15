using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorMeshCopiesTests
    {
        string folder, publishedPath;
        Mesh origin, published;
        AuthorMeshCopy record;

        [SetUp] public void Prepare()
        {
            folder = "Assets/AWMeshCopyTest-" + Guid.NewGuid().ToString("N");
            AuthorAssets.Folder(folder);
            origin = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 }
            };
            AssetDatabase.CreateAsset(origin, folder + "/Origin.asset");
            published = Object.Instantiate(origin);
            publishedPath = folder + "/Owned.asset";
            AssetDatabase.CreateAsset(published, publishedPath);
            record = new AuthorMeshCopy
            {
                owner = "Sleeve|SkinnedMeshRenderer",
                source = AuthorAssets.ObjectId(origin), sourceStamp = "verified source",
                published = AuthorAssets.ObjectId(published), publishedStamp = AuthorMeshCopies.FileAndMeta(publishedPath)
            };
        }

        [TearDown] public void Cleanup() => AssetDatabase.DeleteAsset(folder);

        [Test] public void ReimportedCopyRequiresSameFileAndSourceIdentity()
        {
            AssetDatabase.ImportAsset(publishedPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            published = AssetDatabase.LoadAssetAtPath<Mesh>(publishedPath);
            Assert.That(AuthorMeshCopies.CanReuse(record, origin, "verified source", published), Is.True);
            Assert.That(AuthorMeshCopies.CanReuse(record, origin, "different import", published), Is.False);
            Assert.That(AuthorMeshCopies.CanReuse(record, published, "verified source", published), Is.False);
            Assert.That(AuthorMeshCopies.CanReuse(record, origin, "verified source", null), Is.False);
        }

        [Test] public void UnsavedOwnedMeshChangeRejectsIdenticalOnDiskBytes()
        {
            published.vertices = new[] { Vector3.zero, Vector3.right * 2f, Vector3.up };
            EditorUtility.SetDirty(published);
            Assert.That(AuthorMeshCopies.FileAndMeta(publishedPath), Is.EqualTo(record.publishedStamp));
            Assert.That(AuthorMeshCopies.CanReuse(record, origin, "verified source", published), Is.False);
        }

        [Test] public void SavedOwnedMeshChangeRejectsSameVertexAndSubMeshCounts()
        {
            published.vertices = new[] { Vector3.zero, Vector3.right * 2f, Vector3.up };
            EditorUtility.SetDirty(published);
            AssetDatabase.SaveAssetIfDirty(published);
            Assert.That(published.vertexCount, Is.EqualTo(origin.vertexCount));
            Assert.That(published.subMeshCount, Is.EqualTo(origin.subMeshCount));
            Assert.That(AuthorAssets.ObjectId(published), Is.EqualTo(record.published));
            Assert.That(AuthorMeshCopies.CanReuse(record, origin, "verified source", published), Is.False);
        }
    }
}
