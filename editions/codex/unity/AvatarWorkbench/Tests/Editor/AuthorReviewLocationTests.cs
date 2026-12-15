using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace AvatarWorkbench.Authoring.Tests
{
    public class AuthorReviewLocationTests
    {
        GameObject coat;
        Transform left,first,second;

        [SetUp] public void SetUp()
        {
            coat=new GameObject("Coat");
            left=Child(coat.transform,"Left");
            first=Child(left,"Cuff");
            second=Child(left,"Cuff");
        }
        [TearDown] public void TearDown()=>Object.DestroyImmediate(coat);

        static Transform Child(Transform parent,string name)
        {
            var part=new GameObject(name).transform;
            part.SetParent(parent,false);
            return part;
        }

        [Test] public void AmbiguousAncestor_ShowsBothRealSiblingsEvenWhenOnlyOneChildMatches()
        {
            Child(second,"End");
            var found=AuthorReviewLocations.Find(coat.transform,"Left/Cuff/End",out var match);
            Assert.That(match,Is.EqualTo(ReviewLocationMatch.Ambiguous));
            CollectionAssert.AreEqual(new[]{first,second},found);
            CollectionAssert.AreEqual(new[]{0,1},found.Select(x=>x.GetSiblingIndex()).ToArray());
        }
        [Test] public void MissingNode_LocatesNearestSurvivingParent()
        {
            var found=AuthorReviewLocations.Find(coat.transform,"Left/Gone/End",out var match);
            Assert.That(match,Is.EqualTo(ReviewLocationMatch.NearestParent));
            CollectionAssert.AreEqual(new[]{left},found);
        }
        [Test] public void UniquePath_LocatesTheExactPart()
        {
            var found=AuthorReviewLocations.Find(coat.transform,"Left",out var match);
            Assert.That(match,Is.EqualTo(ReviewLocationMatch.Exact));
            CollectionAssert.AreEqual(new[]{left},found);
        }
    }
}
