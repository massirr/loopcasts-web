using LoopCastsWeb.Services;
using static LoopCastsWeb.Services.StepText;

namespace LoopCastsWeb.Tests;

/// Readable step texts: the texts below are real ones from the live work board (Office, an agent page, a case).
public class StepTextTests
{
    [Fact]   // a triage step: the move becomes its own line, the ticket a quiet reference
    public void Triage_MoveTextReference()
    {
        var p = Parse("New → Content: Customer asks why LoopCasts does not offer anatomy courses (a course idea / catalog question). Ticket T-79, from the form.");

        Assert.Equal("New → Content", p.Move);
        Assert.Equal("Customer asks why LoopCasts does not offer anatomy courses (a course idea / catalog question).",
            Assert.IsType<Paragraph>(Assert.Single(p.Blocks)).Text);
        Assert.Equal("Ticket T-79, from the form.", p.Reference);
    }

    [Fact]   // an agent's question with (1) (2) (3): a lead paragraph and a numbered list
    public void InlinePoints_BecomeANumberedList()
    {
        var p = Parse("Task 74: I need to know what you want before adding anything. (1) What is the 'visible avatar with lessons'? "
            + "(2) 'Each level-course': the first course of each level, or all of them? (3) Draft lessons only, or published?");

        Assert.Null(p.Move);
        Assert.Equal("Task 74: I need to know what you want before adding anything.", Assert.IsType<Paragraph>(p.Blocks[0]).Text);
        var list = Assert.IsType<List>(p.Blocks[1]);
        Assert.True(list.Numbered);
        Assert.Equal(["What is the 'visible avatar with lessons'?", "'Each level-course': the first course of each level, or all of them?",
            "Draft lessons only, or published?"], list.Items);
    }

    [Fact]   // a closing sentence after the last question is a paragraph of its own, not part of point 3
    public void ClosingSentence_AfterTheLastPoint()
    {
        var p = Parse("Before I start: (1) Which course? (2) Drafts only, or published? I will not change anything until you answer.");

        Assert.Equal("Drafts only, or published?", ((List)p.Blocks[1]).Items[1]);
        Assert.Equal("I will not change anything until you answer.", ((Paragraph)p.Blocks[2]).Text);
    }

    [Fact]   // "(id 1) … (id 4)" inside a sentence is not a list: only a run 1, 2, 3 counts
    public void NumbersInASentence_StayText()
    {
        var p = Parse("Courses Beginner (id 1), Intermediate (id 4) and Advanced (id 10) get an intro.");

        Assert.Equal("Courses Beginner (id 1), Intermediate (id 4) and Advanced (id 10) get an intro.",
            Assert.IsType<Paragraph>(Assert.Single(p.Blocks)).Text);
    }

    [Fact]   // bare "1) … 2) …" after a colon also counts
    public void BarePoints_AfterAColon()
    {
        var list = Assert.IsType<List>(Parse("Two things: 1) the duration 2) the title").Blocks[1]);

        Assert.Equal(["the duration", "the title"], list.Items);
    }

    [Fact]   // a long run of sentences: short paragraphs, split only at sentence ends
    public void LongText_ShortParagraphs()
    {
        var sentence = "Marieke approved adding the avatar intro lesson at position 1 in courses 1, 4 and 10, as not-yet-live.";
        var p = Parse($"{sentence} {sentence} {sentence} I still have no video length.");

        Assert.True(p.Blocks.Count > 1);
        Assert.All(p.Blocks, b => Assert.True(((Paragraph)b).Text.Length <= ParagraphMax + sentence.Length));
        Assert.All(p.Blocks, b => Assert.EndsWith(".", ((Paragraph)b).Text));
    }

    [Fact]   // line-based lists and blank-line paragraphs keep their shape
    public void Lines_BulletsAndParagraphs()
    {
        var p = Parse("Done today:\n\n- refund approved\n- reply sent\n\nNothing else.");

        Assert.Equal("Done today:", ((Paragraph)p.Blocks[0]).Text);
        Assert.Equal(["refund approved", "reply sent"], ((List)p.Blocks[1]).Items);
        Assert.False(((List)p.Blocks[1]).Numbered);
        Assert.Equal("Nothing else.", ((Paragraph)p.Blocks[2]).Text);
    }

    [Fact]   // a lead line with bullets under it: the lead stays a paragraph; separate lines stay separate
    public void LeadLine_ThenBullets()
    {
        var p = Parse("Questions:\n- the price\n- the date\nName: Anna\nE-mail: none");

        Assert.Equal("Questions:", ((Paragraph)p.Blocks[0]).Text);
        Assert.Equal(["the price", "the date"], ((List)p.Blocks[1]).Items);
        Assert.Equal("Name: Anna", ((Paragraph)p.Blocks[2]).Text);
        Assert.Equal("E-mail: none", ((Paragraph)p.Blocks[3]).Text);
    }

    [Fact]   // a last point with two questions stays whole
    public void LastPoint_WithTwoQuestions_StaysWhole()
    {
        var list = (List)Parse("(1) Which course? (2) Which? A or B?").Blocks[0];

        Assert.Equal("Which? A or B?", list.Items[1]);
    }

    [Theory]   // empty and short texts stay as they are
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("Content agent (AI) took it.", 1)]
    public void ShortOrEmpty(string? text, int blocks) => Assert.Equal(blocks, Parse(text).Blocks.Count);
}
