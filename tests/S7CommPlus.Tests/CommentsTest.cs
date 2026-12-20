using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>
/// TIA comments against s7commplus: tests/S7CommPlus.Tests/Resources/comments.txt (integration/comment_vectors.py)
/// holds program EXPLORE replies with what s7commplus's CommentCollector resolves from them; the
/// find() tests are ported from s7commplus tests/test_comments.py.
/// </summary>
public class CommentsTest {
    [Fact]
    public void CollectorMatchesPython() {
        string text = TestSupport.ReadText("comments.txt");
        List<string> lines = J.ListOf(text.JSplit("\\r?\\n", -1));
        int cases = 0;
        for (int i = 0; i < lines.Size(); i++) {
            if (!lines.Get(i).JStartsWith("case\t")) {
                continue;
            }
            string[] head = lines.Get(i).JSplit("\t");
            List<string> expected = new();
            for (i++; lines.Get(i).Length != 0; i++) {
                expected.Add(lines.Get(i));
            }
            TestAssert.Lines(expected, Resolve(head[4], J.ParseInt(head[2]), J.ParseInt(head[3])), head[1]);
            cases++;
        }
        Assert.Equal(11, cases);
    }

    /// <summary>What comment_vectors.py prints for a reply: "error", or the languages and every comment.</summary>
    private static List<string> Resolve(string replyHex, int maxComments, int maxDepth) {
        Comments comments;
        try {
            Comments.Collector collector = new Comments.Collector();
            collector.Add(TestSupport.Unhex(replyHex));
            comments = collector.Resolve(maxComments, maxDepth);
        } catch (S7CommPlusException) {
            return J.ListOf("error");
        }
        List<string> output = new();
        output.Add("present\t" + string.Join(",", comments.LanguagesPresent()));
        foreach (string name in comments.Keys.OrderBy(k => k, StringComparer.Ordinal)) {
            List<string> texts = new();
            comments.Languages(name).ForEach((language, comment) => texts.Add(language + "=" + comment));
            output.Add(name + "\t" + string.Join("|", texts));
        }
        return output;
    }

    private static Comments Comments(params string[] entries) {
        // name, language, text triples
        Dictionary<string, Dictionary<string, string>> map = new();
        for (int i = 0; i < entries.Length; i += 3) {
            map.ComputeIfAbsent(entries[i], key => new()).Put(entries[i + 1], entries[i + 2]);
        }
        return new Comments(map);
    }

    [Fact]
    public void FindFallsBackToTheFieldOfEveryElement() {
        Comments comments = Comments("DB1.motors", "en-US", "Motors", "DB1.motors.speed", "en-US", "Motor speed",
                "DB1.motors[2].speed", "en-US", "Second motor speed");
        Assert.Equal("Motor speed", comments.Find("DB1.motors[1].speed"));
        Assert.Equal("Motor speed", comments.Find("DB1.motors[1,2].speed[3]"));
        Assert.Equal("Second motor speed", comments.Find("DB1.motors[2].speed"));
        Assert.Null(comments.Find("DB1.motors[1].current"));
    }

    [Fact]
    public void FindFallsBackToTheElementInEveryOuterElement() {
        Comments comments = Comments("DB1.motors.speeds", "en-US", "All speeds", "DB1.motors.speeds[2]", "en-US",
                "Second speed", "DB1.motors[3].speeds", "en-US", "Speeds of the third motor");
        Assert.Equal("Second speed", comments.Find("DB1.motors[1].speeds[2]"));
        Assert.Equal("All speeds", comments.Find("DB1.motors[1].speeds[1]"));
        Assert.Equal("Speeds of the third motor", comments.Find("DB1.motors[3].speeds[2]"));
    }

    [Fact]
    public void FindKeepsTheDimensionsOfAnIndexTogether() {
        Comments comments = Comments("DB.Grid", "en-US", "Grid", "DB.Grid[10,1].x", "en-US", "First x");
        Assert.Equal("Grid", comments.Find("DB.Grid[11,3]"));
        Assert.Equal("First x", comments.Find("DB.Grid[10,1].x"));
        Assert.Null(comments.Find("DB.Grid[10,2].x"));
    }

    [Fact]
    public void FindReturnsQuicklyForANameWithManyIndexes() {
        Comments comments = Comments("DB" + string.Concat(Enumerable.Repeat(".y", 60)), "en-US", "y");
        Assert.Equal("y", comments.Find("DB" + string.Concat(Enumerable.Repeat(".y[0]", 60))));
        Assert.Null(comments.Find("DB" + string.Concat(Enumerable.Repeat(".z[0]", 60))));
    }

    [Fact]
    public void FindTriesTheNamesInTheOrderOfEverySubsetOfIndexes() {
        Comments comments = Comments("DB.m.s", "en-US", "m.s", "DB.m.s[2]", "en-US", "m.s[2]", "DB.m[1].s", "de-DE",
                "m[1].s", "DB.m.s.t[3]", "en-US", "m.s.t[3]", "DB.m[1].s.t", "en-US", "m[1].s.t", "DB.a[2]", "en-US", "a[2]",
                "DB.a[1].b", "en-US", "a[1].b");
        // what every subset of the indexes, the fewest and the innermost dropped first, gives
        Assert.Equal("m.s[2]", comments.Find("DB.m[1].s[2]", "en-US"));
        Assert.Equal("m[1].s", comments.Find("DB.m[1].s[2]", "de-DE"));
        Assert.Equal("m.s", comments.Find("DB.m[2].s[1]", "en-US"));
        Assert.Null(comments.Find("DB.m[2].s[1]", "de-DE"));
        Assert.Equal("m[1].s.t", comments.Find("DB.m[1].s[2].t[3]", "en-US"));
        Assert.Equal("m.s", comments.Find("DB.m[1,2].s[3]", "en-US"));
        Assert.Equal("m.s", comments.Find("DB.m.s", "en-US"));
        Assert.Null(comments.Find("DB.q[1]", "en-US"));
    }

    [Fact]
    public void FindFallsBackWhenTheLanguageIsMissing() {
        Comments comments = Comments("DB1.values", "de-DE", "Werte", "DB1.values[1]", "en-US", "First value");
        Assert.Equal("Werte", comments.Find("DB1.values[1]", "de-DE"));
        Assert.Equal("Werte", comments.Find("DB1.values[1]"));
        Assert.Equal("Werte", comments.Find("DB1.values[2]"));
        Assert.Equal(new Dictionary<string, string> {["en-US"] = "First value", ["de-DE"] = "Werte"}, comments.Languages("DB1.values[1]"));
        Assert.Equal(new Dictionary<string, string> {["de-DE"] = "Werte"}, comments.Languages("DB1.values[2]"));
        Assert.True(comments.Languages("DB1.other[2]").IsEmpty());
    }

    [Fact]
    public void DefaultIsTheFirstLanguageSeenForEveryName() {
        Comments comments = Comments("DB.a", "en-US", "A", "DB.a", "de-DE", "A-de", "DB.b", "de-DE", "B-de", "DB.b",
                "en-US", "B", "DB.c", "de-DE", "C-de");
        Assert.Equal(J.ListOf("en-US", "de-DE"), comments.LanguagesPresent());
        Assert.Equal("A", comments.Get("DB.a"));
        Assert.Equal("B", comments.Get("DB.b"));
        Assert.Equal("B", comments.Find("DB.b"));
        Assert.Equal("C-de", comments.Get("DB.c"));
        Assert.Null(comments.Get("DB.d"));
    }
}
