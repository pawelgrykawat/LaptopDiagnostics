using System.Text;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace LaptopDiagnostics.Web.Pages;

[RequestSizeLimit(4 * MarketParser.Limit)]
[RequestFormLimits(ValueLengthLimit = 4 * MarketParser.Limit)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MarketModel(AppDbContext db, MarketService market, IMemoryCache cache, ValuationService pricing) : PageModel
{
    private Guid Actor => ((ApplicationUser)HttpContext.Items[typeof(ApplicationUser)]!).Id;
    private string Key => $"market-{Actor}";
    public MarketPreview? Preview { get; private set; }
    public Guid Ticket { get; private set; }
    public List<MarketSummary> Summary { get; private set; } = [];
    public List<MarketImportBatch> Batches { get; private set; } = [];
    public Dictionary<Guid, string> Authors { get; private set; } = [];
    [BindProperty(SupportsGet = true)] public bool Demo { get; set; }
    [TempData] public string? Notice { get; set; }
    public ValuationModel? ModelVersion { get; private set; }
    public ValuationRuleSet Rules { get; private set; } = null!;
    public int Available { get; private set; }
    public bool Changed { get; private set; }
    public int Days => ModelVersion?.Snapshot.WindowDays ?? 180;

    public async Task<IActionResult> OnPostTrainAsync(int days, CancellationToken ct)
    {
        if (!User.IsInRole(AccountRules.Admin)) return Forbid();
        try
        {
            var m = await pricing.Train(Demo, days, Actor, ct);
            Notice = $"Zapisano model nr {m.Id}.";
        }
        catch (PricingException ex) { Notice = ex.Message; }
        return RedirectToPage(new { Demo });
    }

    public async Task<IActionResult> OnPostRulesAsync(string battery, string small, string large, string parts, string minor, string visible, string severe, string limit, string screen, string hinge, string charger, CancellationToken ct)
    {
        if (!User.IsInRole(AccountRules.Admin)) return Forbid();
        try
        {
            var rules = new ValuationRuleSet(Amount(battery), Amount(small), Amount(large), Amount(parts), DateTimeOffset.UtcNow, Actor)
            { Visual = new(Amount(minor), Amount(visible), Amount(severe), Amount(limit), Amount(screen), Amount(hinge), Amount(charger)) };
            await pricing.SaveRules(rules, ct);
            Notice = "Dodano nową wersję parametrów.";
        }
        catch (PricingException ex) { Notice = ex.Message; }
        return RedirectToPage();
    }

    public static decimal Amount(string? value) => decimal.TryParse(value?.Trim().Replace(',', '.'),
        System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture,
        out decimal amount) ? amount : throw new PricingException("Wprowadź poprawną kwotę lub mnożnik.");

    public async Task OnGetAsync(CancellationToken ct)
    {
        ModelVersion = await pricing.Latest(Demo, ct);
        Rules = await pricing.Rules(ct);
        var points = await pricing.Data(Demo, Days, DateOnly.FromDateTime(DateTime.UtcNow), ct);
        Available = points.Length;
        if (ModelVersion is { } model)
            Changed = !points.Select(p => p.Key).SequenceEqual(model.Snapshot.Sample.Select(p => p.Key));
        Summary = await market.SummaryAsync(Demo, ct);
        Batches = await db.MarketBatches.AsNoTracking().Where(b => (b.Channel == MarketChannel.Synthetic) == Demo)
            .OrderByDescending(b => b.CreatedUtc).ToListAsync(ct);
        var ids = Batches.Select(b => b.UserId).ToArray();
        Authors = await db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        if (ModelVersion is { } version) Changed |= Batches.Any(b => b.CreatedUtc > version.TrainedUtc || b.WithdrawnUtc > version.TrainedUtc);
    }

    public async Task<IActionResult> OnPostPreviewAsync(string? source, string? name, string? text, IFormFile? csv, CancellationToken ct)
    {
        Demo = false;
        cache.Remove(Key);
        try
        {
            if (csv != null)
            {
                if (csv.Length is 0 or > MarketParser.Limit) throw new FormatException("CSV musi mieć od 1 B do 1 MiB.");
                using var reader = new StreamReader(csv.OpenReadStream(), new UTF8Encoding(false, true), false);
                Preview = MarketParser.Csv(await reader.ReadToEndAsync(ct));
            }
            else Preview = MarketParser.Paste(text ?? "", source ?? "", name);
            Ticket = Guid.NewGuid();
            cache.Set(Key, (Ticket, Preview), TimeSpan.FromMinutes(15));
        }
        catch (FormatException e) { ModelState.AddModelError("", e.Message); }
        catch (Microsoft.VisualBasic.FileIO.MalformedLineException e)
        { ModelState.AddModelError("", $"Sprawdź cudzysłowy CSV w wierszu {e.LineNumber}."); }
        catch (DecoderFallbackException) { ModelState.AddModelError("", "Wymagany plik UTF-8."); }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        { ModelState.AddModelError("", "Tekst jest zbyt złożony. Podziel go na mniejsze części."); }
        await OnGetAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostImportAsync(Guid ticket, int[] selected, CancellationToken ct)
    {
        if (!cache.TryGetValue<(Guid Id, MarketPreview Data)>(Key, out var entry) || entry.Id != ticket)
            Notice = "Podgląd wygasł lub został zastąpiony. Przygotuj go ponownie.";
        else
        {
            if (selected.Length == 0 || !ModelState.IsValid)
            {
                Ticket = ticket;
                Preview = entry.Data;
                ModelState.AddModelError("", "Zaznacz oferty do importu.");
                await OnGetAsync(ct);
                return Page();
            }
            if (selected.Any(i => i < 0 || i >= entry.Data.Rows.Count)) return BadRequest();
            cache.Remove(Key);
            var batch = await market.ImportAsync(entry.Data, selected, Actor, ct);
            Notice = $"Zapisano {batch.Observations.Count}. Pominięto {batch.Skipped} (odznaczone i duplikaty). Odrzucono {batch.Rejected}.";
        }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostWithdrawAsync(Guid id, CancellationToken ct)
    {
        Notice = await market.WithdrawAsync(id, Actor, ct) ? "Wycofano całą partię. Historia została zachowana." : "Partia niedostępna.";
        return RedirectToPage(new { Demo });
    }
}
