using NUnit.Framework;
using UnityEngine;

namespace AvatarWorkbench.Authoring.Tests
{
    public sealed class AuthorFootwearComparisonTests
    {
        [Test] public void NonSquareReadbackUsesTopLeftSelectionAndActualPixelSize()
        {
            var top = new Rect(.125f,0f,.5f,.25f);
            Assert.That(AuthorFootwearReview.ToReadback(top,800,300), Is.EqualTo(new RectInt(100,225,400,75)));
            Assert.That(AuthorFootwearReview.ToReadback(top,1600,600), Is.EqualTo(new RectInt(200,450,800,150)));
            Assert.That(AuthorFootwearReview.ToReadback(new Rect(.875f,.75f,.25f,.5f),800,300),
                Is.EqualTo(new RectInt(700,0,100,75)));
        }

        [Test] public void OffCenterCropUsesFullFrameStrideAndBottomLeftRows()
        {
            const int width = 12, height = 8;
            var frame = new Color32[width * height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    frame[y * width + x] = new Color32((byte)x,(byte)y,0,255);

            var selected = AuthorFootwearReview.ToReadback(new Rect(.25f,.625f,.5f,.25f),width,height);
            Assert.That(selected,Is.EqualTo(new RectInt(3,1,6,2)));
            var crop = AuthorFootwearReview.CropRows(frame,width,selected);
            Assert.That(crop.Length,Is.EqualTo(12));
            for (int i = 0; i < crop.Length; i++)
                Assert.That(crop[i],Is.EqualTo(new Color32((byte)(3 + i % 6),(byte)(1 + i / 6),0,255)));
        }

        [Test] public void ImageFitExcludesGuiLetterboxAndPillarboxAtNonzeroOrigin()
        {
            var gui = new Rect(8,20,300,300);
            Assert.That(AuthorFootwearReview.FitImage(gui,800,400), Is.EqualTo(new Rect(8,95,300,150)));
            Assert.That(AuthorFootwearReview.FitImage(gui,400,800), Is.EqualTo(new Rect(83,20,150,300)));
        }

        [Test] public void SimultaneousHidingFindsPixelsMaskedBySimilarLookingLayers()
        {
            var foreground = new Color32(220,210,200,255);
            var background = new Color32(32,32,32,255);
            var frame = new[] { foreground, foreground, foreground, foreground };
            var single = new bool[4];
            AuthorFootwearReview.TallyChanges(frame, new[] { foreground, background, foreground, foreground },
                null, single, false, out _);
            AuthorFootwearReview.TallyChanges(frame, new[] { foreground, foreground, background, foreground },
                null, single, false, out _);
            var overlay = new Color32[4];
            int count = AuthorFootwearReview.TallyChanges(frame, new[] { background, background, background, foreground },
                overlay, single, true, out var onlyTogether);
            Assert.AreEqual(3, count);
            Assert.AreEqual(1, onlyTogether);
            Assert.Greater(overlay[0].a, 0);
            Assert.AreEqual(0, overlay[3].a);
            CollectionAssert.AreEqual(new[] { false, true, true, false }, single);
        }

        [Test] public void PixelThresholdUsesAnyRgbChannelAndMarksTheSameLocations()
        {
            var full = new[]{new Color32(20,30,40,255),new Color32(10,10,10,255),new Color32(0,0,0,255)};
            var hidden = new[]{new Color32(13,30,40,0),new Color32(10,2,10,0),new Color32(0,0,200,255)};
            var mask = new Color32[3];
            Assert.That(AuthorFootwearReview.CountChanged(full,hidden,mask),Is.EqualTo(2));
            Assert.That(mask[0].a,Is.Zero);
            Assert.That(mask[1].a,Is.Positive);
            Assert.That(mask[2].a,Is.Positive);
            Assert.That(AuthorFootwearReview.CountChanged(full,full,mask),Is.Zero);
            Assert.That(mask[2].a,Is.Zero);
        }
    }
}
