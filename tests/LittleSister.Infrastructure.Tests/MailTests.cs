using LittleSister.Infrastructure.Ai;
using LittleSister.Infrastructure.Mail;

namespace LittleSister.Infrastructure.Tests;

public class MailTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 24, 10, 32, 7, TimeSpan.FromHours(1));

    private static AiMatch Match(params AiLiveBox[] boxes) => new(new RgbFrame(640, 640, []), boxes, At);

    [Fact]
    public void Text_AufEnglisch_UndUnbekannteObjektartBleibtLesbar()
    {
        var text = MailText.Recording("en", "Yard", At, Match(new AiLiveBox("horse", 0.5f, 0, 0, 1, 1, true)), photo: false);
        Assert.Equal("Horse detected – Yard", text.Subject);
        Assert.Contains("Detected: Horse (50 %)", text.Plain);
        Assert.DoesNotContain("<img", text.Html);
        Assert.StartsWith("Motion detected", MailText.Recording("en", "Yard", At, null, false).Subject);
    }

    [Fact]
    public void Foto_WirdEntzerrtGedrehtUndNurAusloesendeRahmenGezeichnet()
    {
        var match = Match(new AiLiveBox("person", 0.9f, 0.5f, 0.5f, 0.25f, 0.5f, true), new AiLiveBox("dog", 0.9f, 0, 0, 1, 1, false));
        string Filter(double aspect, int rotation, bool boxes)
        {
            var args = MailPhoto.FrameArguments(match, aspect, rotation, boxes).ToList();
            return args[args.IndexOf("-vf") + 1];
        }

        Assert.Equal("scale=640:360", Filter(16.0 / 9, 0, false));
        Assert.Equal("scale=360:640,transpose=clock", Filter(9.0 / 16, 90, false));
        Assert.Equal("scale=640:360,drawbox=x=320:y=180:w=160:h=180:color=0x7aa2ff:t=3,hflip,vflip", Filter(16.0 / 9, 180, true));
    }

    [Fact]
    public void Erkennung_GiltNurFuerDieGeradeBeginnendeAufnahme()
    {
        var matches = new AiMatches();
        var id = Guid.NewGuid();
        matches.Set(id, Match());
        Assert.Null(matches.Take(id, At + AiMatches.MaxAge + TimeSpan.FromSeconds(1)));
        matches.Set(id, Match());
        Assert.NotNull(matches.Take(id, At));
        Assert.Null(matches.Take(id, At));
    }
}
