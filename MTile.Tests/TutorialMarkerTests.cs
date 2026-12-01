using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests;

public class TutorialMarkerTests
{
    [Fact]
    public void Tokens_SplitIntoTextAndIconRuns()
    {
        var lines = InputGlyphs.Parse("Hold {lmb_hold} then {shift}!");
        var l = Assert.Single(lines);
        Assert.Equal(new[] { GlyphKind.Text, GlyphKind.LmbHold, GlyphKind.Text, GlyphKind.Key, GlyphKind.Text },
                     l.Select(r => r.Kind).ToArray());
        Assert.Equal("Shift", l[3].Label);
        Assert.Equal("Hold ", l[0].Label);
    }

    [Fact]
    public void UnknownToken_FallsBackToLiteralText()
    {
        var l = Assert.Single(InputGlyphs.Parse("a {bogus} b"));
        var run = Assert.Single(l);
        Assert.Equal(GlyphKind.Text, run.Kind);
        Assert.Equal("a {bogus} b", run.Label);
    }

    [Fact]
    public void Newline_SplitsLines()
    {
        var lines = InputGlyphs.Parse("one\n{rmb} two");
        Assert.Equal(2, lines.Count);
        Assert.Equal(GlyphKind.Text, lines[0][0].Kind);
        Assert.Equal(GlyphKind.Rmb, lines[1][0].Kind);
    }

    [Theory]
    [InlineData("lmb"), InlineData("lmb_hold"), InlineData("lmb_release"), InlineData("rmb"), InlineData("rmb_hold"),
     InlineData("rmb_release"), InlineData("mouse"), InlineData("shift"), InlineData("space"), InlineData("f"),
     InlineData("1"), InlineData("5"), InlineData("left"), InlineData("right"), InlineData("up"), InlineData("down")]
    public void EveryDocumentedTokenParses(string tok) => Assert.True(InputGlyphs.TryToken(tok, out _));

    public static TheoryData<TutorialGesture> Gestures()
    {
        var d = new TheoryData<TutorialGesture>();
        foreach (TutorialGesture g in Enum.GetValues<TutorialGesture>())
            if (g != TutorialGesture.None) d.Add(g);
        return d;
    }

    [Theory]
    [MemberData(nameof(Gestures))]
    public void GesturePath_IsNonEmptyAndHeldLongerThanAClick(TutorialGesture g)
    {
        var path = GestureDiagram.PathFor(g);
        Assert.NotNull(path);
        Assert.True(path.Duration > 0f);
        var pts = path.HeldPolyline();
        Assert.NotEmpty(pts);
        var (s, e) = path.HeldSpan();
        Assert.True(e - s > InputParser.ClickMaxHoldSeconds);
    }

    [Theory]
    [InlineData(TutorialGesture.SwipeForward), InlineData(TutorialGesture.SwipeDown), InlineData(TutorialGesture.SwipeBack)]
    public void Swipes_MeetTheStabThreshold(TutorialGesture g)
    {
        var pts = GestureDiagram.PathFor(g).HeldPolyline();
        Assert.True((pts[^1] - pts[0]).Length() >= InputParser.StabSwipeThreshold);
    }

    [Fact]
    public void Circle_SweepsPastThresholdOutsideMinRadius()
    {
        var path = GestureDiagram.PathFor(TutorialGesture.Circle);
        var c = path.PressPoint;
        // The parser's own accumulation: only samples at/after MinCircleRadius count.
        float cum = 0f; Vector2? last = null;
        foreach (var p in path.HeldPolyline())
        {
            var d = p - c;
            if (d.Length() < InputParser.MinCircleRadius) continue;
            d.Normalize();
            if (last is { } l) cum += MathF.Atan2(l.X * d.Y - l.Y * d.X, l.X * d.X + l.Y * d.Y);
            last = d;
        }
        Assert.True(MathF.Abs(cum) >= InputParser.CircleAngleThreshold);
    }

    [Theory]
    [InlineData(TutorialGesture.HoldDragRelease), InlineData(TutorialGesture.GrabDragRelease)]
    public void Drags_TravelAwayFromThePress(TutorialGesture g)
    {
        var path = GestureDiagram.PathFor(g);
        var pts = path.HeldPolyline();
        Assert.True((pts[^1] - path.PressPoint).Length() >= InputParser.StabSwipeThreshold);
        Assert.Equal(g == TutorialGesture.HoldDragRelease, path.RightButton);
        Assert.Equal(g == TutorialGesture.GrabDragRelease, path.ShiftHeld);
    }
}
