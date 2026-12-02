using Microsoft.EntityFrameworkCore;
using Relayo.Core.Conversations;
using Relayo.Core.Data;
using Relayo.Core.Files;
using Relayo.Core.Sites;

namespace Relayo.Core.Clients;

/// <summary>Форма компании («Редактировать компанию» в Usedesk). Пустые строки — «не указано».</summary>
public sealed record CompanyInput(string Name, IReadOnlyList<string>? Domains, string? Phone, string? Country, string? City,
    string? Address, string? Note, bool IsVip);

public sealed record CompanyView(Guid Id, string Name, IReadOnlyList<string> Domains, string? Phone, string? Country, string? City,
    string? Address, string? Note, bool IsVip, string? AvatarUrl, int ClientCount, int TicketCount, int? UsedeskId);

/// <summary>Запрос в карточке компании: тема (или начало последнего сообщения) и канал.</summary>
public sealed record CompanyTicketItem(Guid Id, long Number, string Title, Channel Channel, TicketStatus Status);

public sealed record CompanyClientItem(Guid Id, string Label);

/// <summary>Карточка в списке компаний (как в Usedesk): последние запросы и клиенты компании.</summary>
public sealed record CompanyCard(CompanyView Company, IReadOnlyList<CompanyTicketItem> Tickets, IReadOnlyList<CompanyClientItem> Clients);

public sealed record CompanyPage(IReadOnlyList<CompanyCard> Items, int Total);

/// <summary>Компания для выбора: в карточке клиента и в правилах.</summary>
public sealed record CompanyChoice(Guid Id, string Name);

/// <summary>Компании клиентов («Клиенты → Компании»).</summary>
public sealed class ClientCompanyService(RelayoDbContext db, IFileStorage storage, TimeProvider time)
{
    public const int MaxPageSize = 50;

    /// <summary>Сколько запросов и клиентов показывать в карточке списка (дальше — «Ещё…»).</summary>
    public const int CardItems = 5;

    public async Task<CompanyPage> SearchAsync(string? search, int page, int pageSize, CancellationToken ct)
    {
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        page = Math.Max(page, 1);
        var companies = db.ClientCompanies.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = "%" + Like(search.Trim()) + "%";
            companies = companies.Where(c => EF.Functions.Like(c.Name, pattern, "\\"));
        }
        var total = await companies.CountAsync(ct);
        var rows = await companies.OrderBy(c => c.Name).ThenBy(c => c.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var counts = await CountsAsync(rows.Select(c => c.Id).ToList(), ct);

        var cards = new List<CompanyCard>();
        foreach (var c in rows)
        {
            // Компаний на странице немного, а клиентов у компании бывают тысячи: по 5 — отдельными запросами.
            var tickets = await (
                    from t in db.Tickets.AsNoTracking()
                    join cl in db.Clients on t.ClientId equals cl.Id
                    where cl.CompanyId == c.Id && t.MergedIntoId == null
                    orderby t.LastMessageAt descending
                    select new { t.Id, t.Number, t.Subject, t.LastMessagePreview, t.LastClientChannel, t.Status })
                .Take(CardItems).ToListAsync(ct);
            var clients = await db.Clients.AsNoTracking().Where(cl => cl.CompanyId == c.Id)
                .OrderByDescending(cl => cl.CreatedAt)
                .Select(cl => new { cl.Id, cl.ExternalClientId, cl.DisplayName })
                .Take(CardItems).ToListAsync(ct);
            cards.Add(new CompanyCard(
                ToView(c, counts),
                tickets.Select(t => new CompanyTicketItem(t.Id, t.Number, Title(t.Subject, t.LastMessagePreview), t.LastClientChannel, t.Status)).ToList(),
                clients.Select(cl => new CompanyClientItem(cl.Id, TicketService.ClientLabel(cl.Id, cl.ExternalClientId, cl.DisplayName))).ToList()));
        }
        return new CompanyPage(cards, total);
    }

    public async Task<IReadOnlyList<CompanyChoice>> ChoicesAsync(CancellationToken ct) =>
        await db.ClientCompanies.AsNoTracking().OrderBy(c => c.Name).Select(c => new CompanyChoice(c.Id, c.Name)).ToListAsync(ct);

    public async Task<CompanyView> GetAsync(Guid id, CancellationToken ct)
    {
        var company = await db.ClientCompanies.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct)
                      ?? throw NotFound();
        return ToView(company, await CountsAsync([id], ct));
    }

    public async Task<CompanyView> CreateAsync(CompanyInput input, CancellationToken ct)
    {
        var company = new ClientCompany(input.Name, time.GetUtcNow());
        Apply(company, input);
        db.ClientCompanies.Add(company);
        await db.SaveChangesAsync(ct);
        return await GetAsync(company.Id, ct);
    }

    public async Task<CompanyView> UpdateAsync(Guid id, CompanyInput input, CancellationToken ct)
    {
        var company = await FindAsync(id, ct);
        Apply(company, input);
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Перенос из Usedesk: компания с id Usedesk; повторно — нельзя.</summary>
    public async Task<Guid> ImportAsync(CompanyInput input, int usedeskId, CancellationToken ct)
    {
        if (await db.ClientCompanies.AnyAsync(c => c.UsedeskId == usedeskId, ct))
            throw new DomainException(ErrorCodes.InvalidInput, "Already imported");
        var company = new ClientCompany(input.Name, time.GetUtcNow());
        Apply(company, input);
        company.LinkUsedesk(usedeskId);
        db.ClientCompanies.Add(company);
        await db.SaveChangesAsync(ct);
        return company.Id;
    }

    /// <summary>Удаление: клиенты остаются, только без компании. Правила, которые её ставят, — сначала поменять.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var company = await FindAsync(id, ct);
        var value = id.ToString();
        var rules = await db.Rules.AsNoTracking().Select(r => new { r.Name, r.Definition }).ToListAsync(ct);
        if (rules.FirstOrDefault(r => r.Definition.Actions.Any(a => a.Type == "set_company"
                && string.Equals(a.Value, value, StringComparison.OrdinalIgnoreCase))) is { } rule)
            throw new DomainException(ErrorCodes.HasHistory, $"The company is set by the rule “{rule.Name}”");
        await db.Clients.Where(c => c.CompanyId == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.CompanyId, (Guid?)null), ct);
        db.ClientCompanies.Remove(company);
        await db.SaveChangesAsync(ct);
        if (company.AvatarKey is { } key && storage.IsConfigured)
            await storage.DeleteAttachmentAsync(key, ct);
    }

    /// <summary>Аватар — в закрытом бакете вложений, по временной ссылке (как у клиента).</summary>
    public async Task<CompanyView> SetAvatarAsync(Guid id, FileUpload upload, CancellationToken ct)
    {
        var company = await FindAsync(id, ct);
        if (!storage.IsConfigured)
            throw new DomainException(ErrorCodes.StorageNotConfigured, "File storage (S3) is not configured");
        if (upload.Content.Length > ClientService.AvatarMaxBytes)
            throw new DomainException(ErrorCodes.AttachmentTooLarge, "The image must be up to 2 MB");
        var file = AttachmentPolicy.Check([upload], new AttachmentLimits(ClientService.AvatarMaxBytes, ClientService.AvatarTypes)).Single();
        var extension = file.ContentType.Split('/')[1].Replace("jpeg", "jpg");
        var key = $"company-avatars/{company.Id:N}/{WidgetKeys.Create()}.{extension}";
        await storage.PutAttachmentAsync(key, file.Content, file.ContentType, ct);
        var previous = company.AvatarKey;
        company.SetAvatar(key);
        await db.SaveChangesAsync(ct);
        if (previous is not null)
            await storage.DeleteAttachmentAsync(previous, ct);
        return await GetAsync(id, ct);
    }

    public async Task<CompanyView> RemoveAvatarAsync(Guid id, CancellationToken ct)
    {
        var company = await FindAsync(id, ct);
        if (company.AvatarKey is { } key)
        {
            company.SetAvatar(null);
            await db.SaveChangesAsync(ct);
            if (storage.IsConfigured)
                await storage.DeleteAttachmentAsync(key, ct);
        }
        return await GetAsync(id, ct);
    }

    private void Apply(ClientCompany company, CompanyInput? input)
    {
        if (input is null)
            throw new DomainException(ErrorCodes.InvalidInput, "Company details are required");
        company.Update(input.Name, input.Domains, input.Phone, input.Country, input.City, input.Address, input.Note, input.IsVip,
            time.GetUtcNow());
    }

    private async Task<ClientCompany> FindAsync(Guid id, CancellationToken ct) =>
        await db.ClientCompanies.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw NotFound();

    private static DomainException NotFound() => new(ErrorCodes.CompanyNotFound, "Company not found");

    private async Task<Dictionary<Guid, (int Clients, int Tickets)>> CountsAsync(List<Guid> ids, CancellationToken ct)
    {
        var clients = await db.Clients.AsNoTracking().Where(c => c.CompanyId != null && ids.Contains(c.CompanyId.Value))
            .GroupBy(c => c.CompanyId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var tickets = await (
                from t in db.Tickets.AsNoTracking()
                join c in db.Clients on t.ClientId equals c.Id
                where c.CompanyId != null && ids.Contains(c.CompanyId.Value) && t.MergedIntoId == null
                group t by c.CompanyId!.Value into g
                select new { g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return ids.ToDictionary(id => id, id => (
            clients.FirstOrDefault(x => x.Key == id)?.Count ?? 0,
            tickets.FirstOrDefault(x => x.Key == id)?.Count ?? 0));
    }

    private CompanyView ToView(ClientCompany c, Dictionary<Guid, (int Clients, int Tickets)> counts)
    {
        var (clients, tickets) = counts.GetValueOrDefault(c.Id);
        return new CompanyView(c.Id, c.Name, c.Domains, c.Phone, c.Country, c.City, c.Address, c.Note, c.IsVip,
            c.AvatarKey is { } key ? storage.AttachmentUrl(key, "avatar", ClientService.AvatarContentType(key)) : null,
            clients, tickets, c.UsedeskId);
    }

    private static string Title(string? subject, string preview) =>
        !string.IsNullOrWhiteSpace(subject) ? subject : string.IsNullOrWhiteSpace(preview) ? "Chat" : preview;

    private static string Like(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
}
