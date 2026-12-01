using Microsoft.EntityFrameworkCore;
using Relayo.Core.Automation;
using Relayo.Core.Data;

namespace Relayo.Core.Tags;

/// <summary>Тег для выбора и показа у тикета.</summary>
public sealed record TagChoice(Guid Id, string Name);

/// <summary>Тег на странице настроек: сколько тикетов с ним.</summary>
public sealed record TagView(Guid Id, string Name, int TicketCount, DateTimeOffset CreatedAt);

/// <summary>
/// Теги: справочник (страница Tags), теги у тикета (карточка, правила). Новый тег создаётся, когда его впервые ставят
/// тикету — сотрудник вводит имя, как в Usedesk.
/// </summary>
public sealed class TagService(RelayoDbContext db, TimeProvider time)
{
    /// <summary>Тегов у одного тикета: страховка от вставки большого списка.</summary>
    public const int MaxPerTicket = 50;

    /// <summary>Правила, которые ссылаются на тег: условие «тег есть / нет» и действия «добавить / убрать тег».</summary>
    public static readonly string[] RuleActions = ["add_tag", "remove_tag"];

    public const string RuleCondition = "tag";

    public async Task<IReadOnlyList<TagView>> ListAsync(CancellationToken ct)
    {
        var counts = await db.TicketTags.AsNoTracking().GroupBy(t => t.TagId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var tags = await db.Tags.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct);
        return tags.Select(t => new TagView(t.Id, t.Name, counts.GetValueOrDefault(t.Id), t.CreatedAt)).ToList();
    }

    /// <summary>Все теги по алфавиту: для выбора в карточке тикета, фильтре и правилах.</summary>
    public async Task<IReadOnlyList<TagChoice>> ChoicesAsync(CancellationToken ct) =>
        await db.Tags.AsNoTracking().OrderBy(t => t.Name).Select(t => new TagChoice(t.Id, t.Name)).ToListAsync(ct);

    public async Task<TagView> CreateAsync(string name, CancellationToken ct)
    {
        var tag = new Tag(name, time.GetUtcNow());
        if (await db.Tags.AnyAsync(t => t.Name == tag.Name, ct))
            throw new DomainException(ErrorCodes.TagNameTaken, "A tag with this name already exists");
        db.Tags.Add(tag);
        await db.SaveChangesAsync(ct);
        return new TagView(tag.Id, tag.Name, 0, tag.CreatedAt);
    }

    /// <summary>Переименование: у тикетов и в правилах тег тот же (они ссылаются на id).</summary>
    public async Task<TagView> RenameAsync(Guid id, string name, CancellationToken ct)
    {
        var tag = await FindAsync(id, ct);
        tag.Rename(name);
        if (await db.Tags.AnyAsync(t => t.Name == tag.Name && t.Id != id, ct))
            throw new DomainException(ErrorCodes.TagNameTaken, "A tag with this name already exists");
        await db.SaveChangesAsync(ct);
        return (await ListAsync(ct)).Single(t => t.Id == id);
    }

    /// <summary>Удаляет тег и снимает его со всех тикетов. Тег из правил удалить нельзя: правило перестало бы работать молча.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var tag = await FindAsync(id, ct);
        var usedBy = (await db.Rules.AsNoTracking().ToListAsync(ct))
            .Where(r => UsesTag(r.Definition, id)).Select(r => $"rule “{r.Name}”").ToList();
        if (usedBy.Count > 0)
            throw new DomainException(ErrorCodes.HasHistory, $"The tag is used by {string.Join(", ", usedBy.Take(5))}");
        await db.TicketTags.Where(t => t.TagId == id).ExecuteDeleteAsync(ct);
        db.Tags.Remove(tag);
        await db.SaveChangesAsync(ct);
    }

    public static bool UsesTag(RuleDefinition d, Guid id)
    {
        var value = id.ToString();
        return d.WhatAll.Concat(d.WhatAny).Any(c => c.Field == RuleCondition && string.Equals(c.Value, value, StringComparison.OrdinalIgnoreCase))
               || d.Actions.Any(a => RuleActions.Contains(a.Type) && string.Equals(a.Value, value, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Теги по именам; которых нет — создаются. Ключ — имя, как его передали (без учёта регистра).
    /// Тот же тег одновременно мог создать другой запрос: тогда он перечитывается.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, Guid>> EnsureAsync(IEnumerable<string> names, CancellationToken ct)
    {
        var wanted = names.Select(Tag.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0)
            return result;
        for (var attempt = 0; ; attempt++)
        {
            // Имена сравнивает база (без учёта регистра); запрос — пачками, чтобы не упереться в число параметров.
            foreach (var chunk in wanted.Where(n => !result.ContainsKey(n)).Chunk(500))
                foreach (var t in await db.Tags.AsNoTracking().Where(t => chunk.Contains(t.Name)).Select(t => new { t.Id, t.Name }).ToListAsync(ct))
                    result[t.Name] = t.Id;
            var missing = wanted.Where(n => !result.ContainsKey(n)).ToList();
            if (missing.Count == 0)
                return result;
            var now = time.GetUtcNow();
            var created = missing.Select(n => new Tag(n, now)).ToList();
            db.Tags.AddRange(created);
            try
            {
                await db.SaveChangesAsync(ct);
                foreach (var t in created)
                    result[t.Name] = t.Id;
                return result;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                foreach (var t in created)
                    db.Entry(t).State = EntityState.Detached;
            }
        }
    }

    /// <summary>Теги тикетов по алфавиту: для списков и карточки.</summary>
    public static async Task<ILookup<Guid, TagChoice>> ForTicketsAsync(RelayoDbContext db, IReadOnlyCollection<Guid> ticketIds,
        CancellationToken ct)
    {
        if (ticketIds.Count == 0)
            return Array.Empty<(Guid, TagChoice)>().ToLookup(x => x.Item1, x => x.Item2);
        var rows = new List<(Guid TicketId, TagChoice Tag)>();
        foreach (var chunk in ticketIds.Distinct().Chunk(500))
            rows.AddRange((await (from tt in db.TicketTags.AsNoTracking()
                    join t in db.Tags on tt.TagId equals t.Id
                    where chunk.Contains(tt.TicketId)
                    select new { tt.TicketId, t.Id, t.Name }).ToListAsync(ct))
                .Select(x => (x.TicketId, new TagChoice(x.Id, x.Name))));
        return rows.OrderBy(r => r.Tag.Name, StringComparer.OrdinalIgnoreCase).ToLookup(r => r.TicketId, r => r.Tag);
    }

    /// <summary>
    /// Теги тикета целиком (карточка): лишние снимаются, новые имена становятся тегами. Возвращает, изменилось ли что-то.
    /// </summary>
    public async Task<bool> SetTicketTagsAsync(Guid ticketId, IReadOnlyList<string>? names, CancellationToken ct)
    {
        var ticket = await db.Tickets.SingleOrDefaultAsync(t => t.Id == ticketId, ct)
                     ?? throw new DomainException(ErrorCodes.TicketNotFound, "Ticket not found");
        names ??= [];
        if (names.Count > MaxPerTicket)
            throw new DomainException(ErrorCodes.InvalidInput, $"A ticket can have up to {MaxPerTicket} tags");
        var wanted = (await EnsureAsync(names, ct)).Values.ToHashSet();
        var current = await db.TicketTags.Where(t => t.TicketId == ticketId).ToListAsync(ct);
        var removed = current.Where(t => !wanted.Contains(t.TagId)).ToList();
        var added = wanted.Except(current.Select(t => t.TagId)).ToList();
        if (removed.Count == 0 && added.Count == 0)
            return false;
        db.TicketTags.RemoveRange(removed);
        var now = time.GetUtcNow();
        db.TicketTags.AddRange(added.Select(id => new TicketTag(ticketId, id, now)));
        ticket.MarkUpdated(now);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Действие правила «добавить тег». Тег удалили — пропуск с причиной.</summary>
    public async Task<(bool Changed, string? Problem)> AddAsync(Guid ticketId, string? tagValue, CancellationToken ct)
    {
        if (!Guid.TryParse(tagValue, out var tagId) || !await db.Tags.AnyAsync(t => t.Id == tagId, ct))
            return (false, "the tag was deleted");
        if (await db.TicketTags.AnyAsync(t => t.TicketId == ticketId && t.TagId == tagId, ct))
            return (false, null);
        db.TicketTags.Add(new TicketTag(ticketId, tagId, time.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    /// <summary>Действие правила «убрать тег».</summary>
    public async Task<bool> RemoveAsync(Guid ticketId, string? tagValue, CancellationToken ct) =>
        Guid.TryParse(tagValue, out var tagId)
        && await db.TicketTags.Where(t => t.TicketId == ticketId && t.TagId == tagId).ExecuteDeleteAsync(ct) > 0;

    private async Task<Tag> FindAsync(Guid id, CancellationToken ct) =>
        await db.Tags.SingleOrDefaultAsync(t => t.Id == id, ct)
        ?? throw new DomainException(ErrorCodes.TagNotFound, "Tag not found");
}
