using NUnit.Framework;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorFootwearReviewTests
    {
        [Test] public void IsolationKeepsOriginalVisibilityAcrossEveryComparison()
        {
            for (int role = 0; role < 3; role++)
                for (int mode = 0; mode < 3; mode++)
                {
                    Assert.That(AuthorFootwearReview.Visible(false, role, mode), Is.False);
                    bool expected = mode == 0 || (mode == 1 && role != 1) || (mode == 2 && role == 2);
                    Assert.That(AuthorFootwearReview.Visible(true, role, mode), Is.EqualTo(expected));
                }
        }
    }
}
