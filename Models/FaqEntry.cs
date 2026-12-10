namespace LoopCastsWeb.Models;

/// #164: an FAQ entry the Support agent proposed and Marieke approved; /api/public/faq serves it after faq.md,
/// so the chat assistant can use it. Public text: no names, addresses or ticket text (Faq.CheckAsync).
public class FaqEntry
{
    public const int QuestionMax = 200, AnswerMax = 1000;
    public int Id { get; set; }
    public string Question { get; set; } = "";   // unique, case-insensitive (checked before approval)
    public string Answer { get; set; } = "";
    public DateTime AddedAt { get; set; }         // UTC
    public string AddedBy { get; set; } = "";     // who approved it
}
