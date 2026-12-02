using System.Data.Common;
using System.Net;
using System.Net.Sockets;
using MySqlConnector;
using Relayo.Core;

namespace Relayo.Internal.Usedesk;

/// <summary>
/// Сотрудник Usedesk (users). <paramref name="Guid"/> — objectGUID из users_guid_migration, если нашёлся;
/// <paramref name="GroupId"/> и <paramref name="DefaultGroupId"/> — user_groups.id из user_group_id и default_group.
/// </summary>
public sealed record UsedeskUser(int Id, string Email, string Name, string? Position, string? Phone, string Role, string Lang,
    bool Deleted, bool Active, string? Guid, int? GroupId = null, int? DefaultGroupId = null);

/// <summary>Группа сотрудников Usedesk (user_groups).</summary>
public sealed record UsedeskGroup(int Id, string Name, bool Deleted, bool Demo, bool CustomWorkingTime, bool PersonalDataAccess);

/// <summary>Канал Usedesk (company_email_channels): общая таблица каналов всех видов, а у почты — ещё и подключения.</summary>
public sealed record UsedeskChannel(
    int Id,
    string Name,
    string? Type,
    string? SubType,
    bool Deleted,
    string IncomingConnection,
    string? ImapHost,
    int? ImapPort,
    string? ImapUsername,
    string? ImapPassword,
    string? ImapEncrypted,
    string? FromEmail,
    string? MainEmail,
    string? SmtpHost,
    int? SmtpPort,
    string? SmtpUsername,
    string? SmtpPassword,
    string? SmtpEncrypted,
    bool Unencrypted,
    bool Quotes,
    string? OutgoingConnection = null,
    string? InternalEmail = null);

/// <summary>Telegram-бот Usedesk (telegram_settings). Токен — открытым текстом: не логировать и не отдавать наружу.</summary>
public sealed record UsedeskTelegram(int Id, int? ChannelId, string? Token);

/// <summary>Подключение Pact (pact_settings): через него в Usedesk работал WhatsApp.</summary>
public sealed record UsedeskPact(int Id, int? ChannelId, string? ProviderType, string? AccountName, bool Active, bool GroupChats,
    bool Deleted = false);

public sealed record UsedeskWidget(
    int Id,
    int? ChannelId,
    string? Name,
    string? Title,
    string Color,
    bool Attachment,
    int ZIndex,
    string Language,
    string? BadgeText,
    string? BadgeTextColor,
    string? BadgeColor,
    int BadgeFontSize,
    string Alignment,
    string? ButtonColor,
    string? OperatorName,
    int ShowTooltipType,
    bool HideOnOutsideClick,
    bool TopicsRequired,
    bool CallbackEnabled,
    bool AllowRating,
    string? CustomFields);

/// <summary>Пункты виджета (messenger_settings): active_json и ссылки на соцсети.</summary>
public sealed record UsedeskMessenger(int? ChannelId, string? ActiveJson, string? FacebookUrl, string? VkUrl, string? ViberUrl,
    string? TgUrl, string? OkUrl, string? InstaUrl);

/// <summary>Правило Usedesk (triggers) вместе с событиями, условиями и действиями (docs/usedesk-migration.md, 2.12).</summary>
public sealed record UsedeskTrigger(
    int Id,
    string Name,
    string? Description,
    bool Enabled,
    bool Manual,
    int Position,
    bool UseWordForms,
    bool IgnoreHtml,
    bool TimeBased,
    IReadOnlyList<UsedeskTriggerTarget> Targets,
    IReadOnlyList<UsedeskTriggerCondition> Conditions,
    IReadOnlyList<UsedeskTriggerAction> Actions,
    bool Deleted = false);

/// <summary>Событие правила (trigger_targets): что произошло и «было» → «стало».</summary>
public sealed record UsedeskTriggerTarget(string Boolean, string Target, string? Condition, string? Value, string? NewValue);

/// <summary>Условие правила (trigger_conditions).</summary>
public sealed record UsedeskTriggerCondition(string Boolean, string Target, string? TargetSubtype, string? Condition, string? Value);

/// <summary>Действие правила (trigger_actions); порядок — по id.</summary>
public sealed record UsedeskTriggerAction(int Id, string Action, string? Value, string? PostBody);

/// <summary>Вариант списка доп. поля (ticket_field_options), без удалённых.</summary>
public sealed record UsedeskFieldOption(int Id, string? Value, int Order, bool Hidden, bool Deleted = false);

/// <summary>Условие показа доп. поля (ticket_field_conditions): устроено как условие правила.</summary>
public sealed record UsedeskFieldCondition(string Boolean, string Target, string? Condition, string? Value);

/// <summary>
/// Доп. поле тикета (ticket_fields, docs/usedesk-migration.md, 2.13). <paramref name="TypeId"/>: 1 — текст, 2 — список,
/// 3 — флажок, 4 — связанный список (дочернее поле <paramref name="ParentFieldId"/>).
/// </summary>
public sealed record UsedeskField(
    int Id,
    string Name,
    int TypeId,
    int? ParentFieldId,
    bool Required,
    bool Active,
    bool Hidden,
    bool AddTag,
    string? Mask,
    bool Api,
    int Sort,
    IReadOnlyList<UsedeskFieldOption> Options,
    IReadOnlyList<UsedeskFieldCondition> Conditions,
    bool Deleted = false);

/// <summary>
/// Цель политики SLA (sla_options): метрика (sla_option_types.key: first_reply_time / next_reply_time / close_time,
/// в коде Usedesk — first_reply / next_reply / close), приоритет (sla_priorities.key; null — без приоритета) и время
/// в секундах (0 — цели нет).
/// </summary>
public sealed record UsedeskSlaTarget(int Id, string? Metric, string? Priority, long Seconds);

/// <summary>
/// Политика SLA Usedesk (sla, docs/usedesk-migration.md, 2.16). <paramref name="ChannelId"/> — канал политики
/// (наследие, с 2022 года не используется).
/// </summary>
public sealed record UsedeskSlaPolicy(int Id, string Name, bool Enabled, bool IsDefault, bool Deleted, bool UseWorkTime,
    bool CountPrivateComments, bool ByAssignee, int Sort, int? ChannelId, IReadOnlyList<UsedeskSlaTarget> Targets);

/// <summary>
/// Компания клиентов Usedesk (client_companies). <paramref name="Address"/> — PHP serialize() {country, city, address};
/// <paramref name="ClientCount"/> — сколько клиентов в ней в Usedesk.
/// </summary>
public sealed record UsedeskCompany(int Id, string Name, string? Note, string? Domains, string? Phone, string? Address, bool Vip,
    string? Avatar, int ClientCount = 0);

/// <summary>Всё, что импорт настроек читает из Usedesk: записей немного, читаются разом.</summary>
/// <param name="Rules">null — таблиц правил в базе нет.</param>
/// <param name="Fields">null — таблиц доп. полей в базе нет.</param>
/// <param name="Sla">null — таблиц SLA в базе нет.</param>
/// <param name="Companies">null — таблицы компаний клиентов в базе нет.</param>
public sealed record UsedeskSnapshot(
    IReadOnlyList<UsedeskUser> Users,
    IReadOnlyList<UsedeskChannel> Channels,
    IReadOnlyList<UsedeskTelegram> Telegram,
    IReadOnlyList<UsedeskPact> Pact,
    IReadOnlyList<UsedeskWidget> Widgets,
    IReadOnlyList<UsedeskMessenger> Messengers,
    bool GuidTableFound,
    IReadOnlyList<UsedeskGroup> Groups,
    IReadOnlyList<UsedeskTrigger>? Rules = null,
    IReadOnlyList<UsedeskField>? Fields = null,
    IReadOnlyList<UsedeskSlaPolicy>? Sla = null,
    IReadOnlyList<UsedeskCompany>? Companies = null);

public sealed record UsedeskLogin(string Host, int Port, string Database, string Username, string Password, int CompanyId);

/// <summary>
/// Чтение базы Usedesk (MySQL). Только SELECT, только записи нашей компании (company_id). Хватает пользователя MySQL
/// с правом чтения.
/// </summary>
public sealed class UsedeskSource
{
    private const int TableNotFound = 1146;

    private static MySqlConnection Connect(UsedeskLogin login, string server) => new(new MySqlConnectionStringBuilder
    {
        Server = server,
        // Несколько адресов (см. ServerAddressesAsync) — по порядку, а не по кругу.
        LoadBalance = MySqlLoadBalance.FailOver,
        Port = (uint)login.Port,
        Database = login.Database,
        UserID = login.Username,
        Password = login.Password,
        SslMode = MySqlSslMode.Preferred,
        // MySQL 8 (caching_sha2_password) без TLS принимает пароль только зашифрованным открытым ключом RSA
        // сервера — разрешаем его запросить, как allowPublicKeyRetrieval в DBeaver. С TLS ключ не запрашивается.
        AllowPublicKeyRetrieval = true,
        ConnectionTimeout = 10,
        DefaultCommandTimeout = 60,
        // Нулевые даты MySQL (0000-00-00) читаются как DateTime.MinValue, а не ошибкой.
        ConvertZeroDateTime = true,
        Pooling = false,
        CharacterSet = "utf8mb4",
    }.ConnectionString);

    /// <summary>Проверка подключения: версия сервера и сколько записей нашей компании видно.</summary>
    public async Task<string> CheckAsync(UsedeskLogin login, CancellationToken ct)
    {
        await using var db = await OpenAsync(login, ct);
        var version = db.ServerVersion;
        var users = await CountAsync(db, "SELECT COUNT(*) FROM users WHERE company_id = @company", login.CompanyId, ct);
        var channels = await CountAsync(db, "SELECT COUNT(*) FROM company_email_channels WHERE company_id = @company", login.CompanyId, ct);
        var widgets = await CountAsync(db, "SELECT COUNT(*) FROM usedesk_widget WHERE company_id = @company", login.CompanyId, ct);
        if (users == 0 && channels == 0)
            throw new DomainException(ErrorCodes.InvalidInput,
                $"Connected to MySQL {version}, but company {login.CompanyId} has no users and channels. Check the company id");
        return $"Connected to MySQL {version}. Company {login.CompanyId}: users {users}, channels {channels}, widgets {widgets}.";
    }

    public async Task<UsedeskSnapshot> ReadAsync(UsedeskLogin login, CancellationToken ct)
    {
        await using var db = await OpenAsync(login, ct);
        var company = login.CompanyId;

        var users = await ListAsync(db, """
            SELECT id, email, name, position, phone, role, lang, deleted, status, user_group_id, default_group
            FROM users WHERE company_id = @company ORDER BY id
            """, company, r => new UsedeskUser(Int(r, "id"), Str(r, "email") ?? "", Str(r, "name") ?? "", Str(r, "position"),
            Str(r, "phone"), Str(r, "role") ?? "", Str(r, "lang") ?? "ru", Bool(r, "deleted"), Bool(r, "status"), null,
            GroupRef(r, "user_group_id"), GroupRef(r, "default_group")), ct);

        var groups = await ListAsync(db, """
            SELECT id, name, deleted, is_demo, custom_working_time, client_personal_data_access
            FROM user_groups WHERE company_id = @company ORDER BY id
            """, company, r => new UsedeskGroup(Int(r, "id"), Str(r, "name") ?? "", Bool(r, "deleted"), Bool(r, "is_demo"),
            Bool(r, "custom_working_time"), Bool(r, "client_personal_data_access")), ct);

        // objectGUID из LDAP — в отдельной таблице: в users.guid его очистили (docs/usedesk-migration.md, 2.1).
        var guidTableFound = true;
        try
        {
            var guids = await ListAsync(db, """
                SELECT g.original_id, g.duplicate_guid FROM users_guid_migration g
                JOIN users u ON u.id = g.original_id WHERE u.company_id = @company
                """, company, r => (Id: Int(r, "original_id"), Guid: Str(r, "duplicate_guid")), ct);
            var byUser = guids.GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Guid);
            users = users.Select(u => byUser.TryGetValue(u.Id, out var guid) ? u with { Guid = guid } : u).ToList();
        }
        catch (MySqlException ex) when (ex.Number == TableNotFound)
        {
            guidTableFound = false;
        }

        var channels = await ListAsync(db, """
            SELECT id, name, type, sub_type, deleted, incoming_connection, imap_host, imap_port, imap_username, imap_password,
                   imap_encrypted, from_email, main_email, smtp_host, smtp_port, smtp_username, smtp_password, smtp_encrypted,
                   unencrypted_connection, quotes, outgoing_connection, internal_email
            FROM company_email_channels WHERE company_id = @company ORDER BY id
            """, company, r => new UsedeskChannel(Int(r, "id"), Str(r, "name") ?? "", Str(r, "type"), Str(r, "sub_type"),
            Bool(r, "deleted"), Str(r, "incoming_connection") ?? "", Str(r, "imap_host"), IntOrNull(r, "imap_port"),
            Str(r, "imap_username"), Str(r, "imap_password"), Str(r, "imap_encrypted"), Str(r, "from_email"), Str(r, "main_email"),
            Str(r, "smtp_host"), IntOrNull(r, "smtp_port"), Str(r, "smtp_username"), Str(r, "smtp_password"),
            Str(r, "smtp_encrypted"), Bool(r, "unencrypted_connection"), Bool(r, "quotes"),
            Str(r, "outgoing_connection"), Str(r, "internal_email")), ct);

        var telegram = await ListAsync(db, "SELECT id, token, channel_id FROM telegram_settings WHERE company_id = @company ORDER BY id",
            company, r => new UsedeskTelegram(Int(r, "id"),
                int.TryParse(Str(r, "channel_id"), out var channelId) ? channelId : null, Str(r, "token")), ct);

        var pact = await ListAsync(db, """
            SELECT id, channel_id, provider_type, account_name, is_active, group_chats, deleted_at IS NOT NULL AS deleted
            FROM pact_settings WHERE company_id = @company ORDER BY id
            """, company, r => new UsedeskPact(Int(r, "id"), IntOrNull(r, "channel_id"), Str(r, "provider_type"),
            Str(r, "account_name"), Bool(r, "is_active"), Bool(r, "group_chats"), Bool(r, "deleted")), ct);

        var widgets = await ListAsync(db, """
            SELECT id, company_email_channel_id, name, title, color, attachment, z_index, language, badge_text, badge_text_color,
                   badge_color, badge_font_size, aligment, button_color, operator_name, show_tooltip_type,
                   hide_when_clicked_outside, topics_required, chat_callback_enabled, allow_rating, custom_fields
            FROM usedesk_widget WHERE company_id = @company ORDER BY id
            """, company, r => new UsedeskWidget(Int(r, "id"), IntOrNull(r, "company_email_channel_id"), Str(r, "name"),
            Str(r, "title"), Str(r, "color") ?? "", Bool(r, "attachment"), Int(r, "z_index"), Str(r, "language") ?? "",
            Str(r, "badge_text"), Str(r, "badge_text_color"), Str(r, "badge_color"), Int(r, "badge_font_size"),
            Str(r, "aligment") ?? "right", Str(r, "button_color"), Str(r, "operator_name"), Int(r, "show_tooltip_type"),
            Bool(r, "hide_when_clicked_outside"), Bool(r, "topics_required"), Bool(r, "chat_callback_enabled"),
            Bool(r, "allow_rating"), Str(r, "custom_fields")), ct);

        var messengers = await ListAsync(db, """
            SELECT channel_id, active_json, facebook_url, vk_url, viber_url, tg_url, ok_url, insta_url
            FROM messenger_settings WHERE company_id = @company ORDER BY id
            """, company, r => new UsedeskMessenger(IntOrNull(r, "channel_id"), Str(r, "active_json"), Str(r, "facebook_url"),
            Str(r, "vk_url"), Str(r, "viber_url"), Str(r, "tg_url"), Str(r, "ok_url"), Str(r, "insta_url")), ct);

        var rules = await ReadRulesAsync(db, company, ct);
        var fields = await ReadFieldsAsync(db, company, ct);
        var sla = await ReadSlaAsync(db, company, ct);
        var companies = await ReadCompaniesAsync(db, company, ct);

        return new UsedeskSnapshot(users, channels, telegram, pact, widgets, messengers, guidTableFound, groups, rules, fields, sla,
            companies);
    }

    /// <summary>
    /// Доп. поля нашей компании в порядке карточки (sort, затем id), с удалёнными полями и вариантами: на них ссылаются
    /// старые тикеты и правила, переносятся помеченными.
    /// null — таблиц доп. полей в базе нет.
    /// </summary>
    private static async Task<List<UsedeskField>?> ReadFieldsAsync(MySqlConnection db, int company, CancellationToken ct)
    {
        try
        {
            var fields = await ListAsync(db, """
                SELECT id, name, ticket_field_type_id, parent_field_id, required, active, hidden, add_tag, mask, api, sort, deleted
                FROM ticket_fields WHERE company_id = @company ORDER BY sort, id
                """, company, r => (Id: Int(r, "id"), Name: Str(r, "name") ?? "", Type: Int(r, "ticket_field_type_id"),
                Parent: IntOrNull(r, "parent_field_id") is > 0 and var p ? p : (int?)null, Required: Bool(r, "required"),
                Active: Bool(r, "active"), Hidden: Bool(r, "hidden"), AddTag: Bool(r, "add_tag"), Mask: Str(r, "mask"),
                Api: Bool(r, "api"), Sort: Int(r, "sort"), Deleted: Bool(r, "deleted")), ct);

            // `order` и `condition` — зарезервированные слова MySQL: в обратных кавычках.
            var options = (await ListAsync(db, """
                SELECT o.id, o.ticket_field_id, o.value, o.`order`, o.hidden, o.deleted_at IS NOT NULL AS deleted
                FROM ticket_field_options o JOIN ticket_fields f ON f.id = o.ticket_field_id
                WHERE f.company_id = @company ORDER BY o.`order`, o.id
                """, company, r => (Field: Int(r, "ticket_field_id"), Item: new UsedeskFieldOption(Int(r, "id"), Str(r, "value"),
                Int(r, "order"), Bool(r, "hidden"), Bool(r, "deleted"))), ct))
                .ToLookup(x => x.Field, x => x.Item);
            var conditions = (await ListAsync(db, """
                SELECT c.ticket_field_id, c.`boolean`, c.target, c.`condition`, c.value
                FROM ticket_field_conditions c JOIN ticket_fields f ON f.id = c.ticket_field_id
                WHERE f.company_id = @company ORDER BY c.id
                """, company, r => (Field: Int(r, "ticket_field_id"), Item: new UsedeskFieldCondition(Str(r, "boolean") ?? "and",
                Str(r, "target") ?? "", Str(r, "condition"), Str(r, "value"))), ct))
                .ToLookup(x => x.Field, x => x.Item);

            return fields.Select(f => new UsedeskField(f.Id, f.Name, f.Type, f.Parent, f.Required, f.Active, f.Hidden, f.AddTag,
                f.Mask, f.Api, f.Sort, options[f.Id].ToList(), conditions[f.Id].ToList(), f.Deleted)).ToList();
        }
        catch (MySqlException ex) when (ex.Number == TableNotFound)
        {
            return null;
        }
    }

    /// <summary>Компании клиентов нашей компании по имени; null — таблицы нет.</summary>
    private static async Task<List<UsedeskCompany>?> ReadCompaniesAsync(MySqlConnection db, int company, CancellationToken ct)
    {
        try
        {
            var clients = (await ListAsync(db, """
                SELECT client_company_id, COUNT(*) AS clients FROM clients
                WHERE company_id = @company AND client_company_id IS NOT NULL GROUP BY client_company_id
                """, company, r => (Id: Int(r, "client_company_id"), Count: Int(r, "clients")), ct))
                .ToDictionary(x => x.Id, x => x.Count);
            return await ListAsync(db, """
                SELECT id, name, note, domains, phone, address, vip, avatar
                FROM client_companies WHERE company_id = @company ORDER BY name, id
                """, company, r => new UsedeskCompany(Int(r, "id"), Str(r, "name") ?? "", Str(r, "note"), Str(r, "domains"),
                Str(r, "phone"), Str(r, "address"), Bool(r, "vip"), Str(r, "avatar"), clients.GetValueOrDefault(Int(r, "id"))), ct);
        }
        catch (MySqlException ex) when (ex.Number == TableNotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// Политики SLA нашей компании с целями, в порядке Usedesk (sort, затем id), удалённые — в конце: на них ссылаются
    /// правила и старые тикеты, переносятся помеченными. null — таблиц SLA в базе нет.
    /// </summary>
    private static async Task<List<UsedeskSlaPolicy>?> ReadSlaAsync(MySqlConnection db, int company, CancellationToken ct)
    {
        try
        {
            // `default` — зарезервированное слово MySQL: в обратных кавычках.
            var policies = await ListAsync(db, """
                SELECT id, name, enabled, `default`, deleted, use_work_time, count_private_comments, by_assignee, sort, channel_id
                FROM sla WHERE company_id = @company ORDER BY deleted, sort, id
                """, company, r => (Id: Int(r, "id"), Name: Str(r, "name") ?? "", Enabled: Bool(r, "enabled"),
                IsDefault: Bool(r, "default"), Deleted: Bool(r, "deleted"), UseWorkTime: Bool(r, "use_work_time"),
                CountPrivate: Bool(r, "count_private_comments"), ByAssignee: Bool(r, "by_assignee"), Sort: Int(r, "sort"),
                Channel: IntOrNull(r, "channel_id") is > 0 and var c ? c : (int?)null), ct);
            // Метрика и приоритет — по ключам справочников: id справочников у разных установок Usedesk могут различаться.
            var targets = (await ListAsync(db, """
                SELECT o.id, o.sla_id, t.`key` AS metric, p.`key` AS priority, o.value
                FROM sla_options o JOIN sla s ON s.id = o.sla_id
                LEFT JOIN sla_option_types t ON t.id = o.sla_option_type_id
                LEFT JOIN sla_priorities p ON p.id = o.priority_id
                WHERE s.company_id = @company ORDER BY o.id
                """, company, r => (Policy: Int(r, "sla_id"), Item: new UsedeskSlaTarget(Int(r, "id"), Str(r, "metric"),
                Str(r, "priority"), r["value"] is DBNull ? 0 : Convert.ToInt64(r["value"]))), ct))
                .ToLookup(x => x.Policy, x => x.Item);

            return policies.Select(p => new UsedeskSlaPolicy(p.Id, p.Name, p.Enabled, p.IsDefault, p.Deleted, p.UseWorkTime,
                p.CountPrivate, p.ByAssignee, p.Sort, p.Channel, targets[p.Id].ToList())).ToList();
        }
        catch (MySqlException ex) when (ex.Number == TableNotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// Правила нашей компании, с удалёнными (переносятся выключенными), в порядке применения: position, затем id (у Usedesk бывают одинаковые).
    /// null — таблиц правил в базе нет.
    /// </summary>
    private static async Task<List<UsedeskTrigger>?> ReadRulesAsync(MySqlConnection db, int company, CancellationToken ct)
    {
        try
        {
            var triggers = await ListAsync(db, """
                SELECT id, name, description, enabled, manual_starting, position, use_word_forms, ignore_html, is_time_based, deleted
                FROM triggers WHERE company_id = @company ORDER BY deleted, position, id
                """, company, r => (Id: Int(r, "id"), Name: Str(r, "name") ?? "", Description: Str(r, "description"),
                Enabled: Bool(r, "enabled"), Manual: Bool(r, "manual_starting"), Position: Int(r, "position"),
                WordForms: Bool(r, "use_word_forms"), IgnoreHtml: Bool(r, "ignore_html"), TimeBased: Bool(r, "is_time_based"),
                Deleted: Bool(r, "deleted")), ct);

            // `condition` — зарезервированное слово MySQL: в обратных кавычках.
            var targets = (await ListAsync(db, """
                SELECT e.trigger_id, e.`boolean`, e.target, e.`condition`, e.value, e.new_value
                FROM trigger_targets e JOIN triggers t ON t.id = e.trigger_id
                WHERE t.company_id = @company ORDER BY e.id
                """, company, r => (Rule: Int(r, "trigger_id"), Item: new UsedeskTriggerTarget(Str(r, "boolean") ?? "and",
                Str(r, "target") ?? "", Str(r, "condition"), Str(r, "value"), Str(r, "new_value"))), ct))
                .ToLookup(x => x.Rule, x => x.Item);
            var conditions = (await ListAsync(db, """
                SELECT c.trigger_id, c.`boolean`, c.target, c.target_subtype, c.`condition`, c.value
                FROM trigger_conditions c JOIN triggers t ON t.id = c.trigger_id
                WHERE t.company_id = @company ORDER BY c.id
                """, company, r => (Rule: Int(r, "trigger_id"), Item: new UsedeskTriggerCondition(Str(r, "boolean") ?? "and",
                Str(r, "target") ?? "", Str(r, "target_subtype"), Str(r, "condition"), Str(r, "value"))), ct))
                .ToLookup(x => x.Rule, x => x.Item);
            var actions = (await ListAsync(db, """
                SELECT a.id, a.trigger_id, a.action, a.value, a.post_body
                FROM trigger_actions a JOIN triggers t ON t.id = a.trigger_id
                WHERE t.company_id = @company ORDER BY a.id
                """, company, r => (Rule: Int(r, "trigger_id"), Item: new UsedeskTriggerAction(Int(r, "id"), Str(r, "action") ?? "",
                Str(r, "value"), Str(r, "post_body"))), ct))
                .ToLookup(x => x.Rule, x => x.Item);

            return triggers.Select(t => new UsedeskTrigger(t.Id, t.Name, t.Description, t.Enabled, t.Manual, t.Position,
                t.WordForms, t.IgnoreHtml, t.TimeBased, targets[t.Id].ToList(), conditions[t.Id].ToList(),
                actions[t.Id].ToList(), t.Deleted)).ToList();
        }
        catch (MySqlException ex) when (ex.Number == TableNotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// Адреса сервера для подключения: IPv4, если они есть. .NET пробует адреса в порядке DNS, обычно сначала IPv6;
    /// если IPv6-адрес у имени есть, но по нему сервер не отвечает, всё время подключения уходит на него
    /// (Connect Timeout expired), хотя DBeaver и другие Java-клиенты, предпочитающие IPv4, подключаются.
    /// </summary>
    private static async Task<string> ServerAddressesAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out _))
            return host;
        try
        {
            return PreferIPv4(await Dns.GetHostAddressesAsync(host, ct)) ?? host;
        }
        catch (SocketException)
        {
            // Имя не разрешилось — пусть ошибку сообщит драйвер, как раньше.
            return host;
        }
    }

    internal static string? PreferIPv4(IReadOnlyList<IPAddress> addresses)
    {
        var ipv4 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToList();
        var chosen = ipv4.Count > 0 ? ipv4 : addresses;
        return chosen.Count == 0 ? null : string.Join(",", chosen.Select(a => a.ToString()));
    }

    /// <summary>Попыток подключения: до сервера Usedesk по VPN подключение иногда не успевает за ConnectionTimeout.</summary>
    internal const int ConnectAttempts = 3;

    private static async Task<MySqlConnection> OpenAsync(UsedeskLogin login, CancellationToken ct)
    {
        var server = await ServerAddressesAsync(login.Host, ct);
        for (var attempt = 1; ; attempt++)
        {
            var db = Connect(login, server);
            try
            {
                await db.OpenAsync(ct);
                return db;
            }
            catch (MySqlException ex)
            {
                await db.DisposeAsync();
                // Неверный пароль или база не повторяем: следующая попытка ответит тем же.
                if (attempt >= ConnectAttempts || !IsTransientConnect(ex))
                    throw new DomainException(ErrorCodes.UsedeskUnavailable,
                        $"Could not connect to the Usedesk database: {ex.Message}" + (attempt > 1 ? $" ({attempt} attempts)" : ""));
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
            }
        }
    }

    internal static bool IsTransientConnect(MySqlException ex) =>
        ex.IsTransient || ex.ErrorCode == MySqlErrorCode.UnableToConnectToHost;

    private static async Task<long> CountAsync(MySqlConnection db, string sql, int company, CancellationToken ct)
    {
        await using var command = new MySqlCommand(sql, db);
        command.Parameters.AddWithValue("@company", company);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
    }

    private static async Task<List<T>> ListAsync<T>(MySqlConnection db, string sql, int company, Func<DbDataReader, T> map,
        CancellationToken ct)
    {
        await using var command = new MySqlCommand(sql, db);
        command.Parameters.AddWithValue("@company", company);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await reader.ReadAsync(ct))
            list.Add(map(reader));
        return list;
    }

    private static string? Str(DbDataReader r, string column)
    {
        var value = r[column];
        return value is DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static int? IntOrNull(DbDataReader r, string column) => r[column] is DBNull ? null : Convert.ToInt32(r[column]);

    private static int Int(DbDataReader r, string column) => IntOrNull(r, column) ?? 0;

    /// <summary>Ссылка на группу: 0 в Usedesk — «без группы».</summary>
    private static int? GroupRef(DbDataReader r, string column) => IntOrNull(r, column) is > 0 and var id ? id : null;

    /// <summary>tinyint(1) приходит как bool, int — как число: оба сводятся к «не ноль».</summary>
    private static bool Bool(DbDataReader r, string column) => r[column] switch
    {
        DBNull => false,
        bool b => b,
        var v => Convert.ToInt64(v) != 0,
    };
}
