using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Relayo.Core.Automation;
using Relayo.Core.Channels;
using Relayo.Core.Clients;
using Relayo.Core.Conversations;
using Relayo.Core.Files;
using Relayo.Core.Sites;
using Relayo.Core.Usedesk;

namespace Relayo.Core.Data;

internal sealed class SiteConfiguration : IEntityTypeConfiguration<Site>
{
    public void Configure(EntityTypeBuilder<Site> b)
    {
        b.HasKey(s => s.Id);
        b.Property(s => s.Code).HasMaxLength(Site.CodeMaxLength);
        b.HasIndex(s => s.Code).IsUnique();
        b.Property(s => s.Name).HasMaxLength(Site.NameMaxLength);
    }
}

internal sealed class SiteKeyConfiguration : IEntityTypeConfiguration<SiteKey>
{
    public void Configure(EntityTypeBuilder<SiteKey> b)
    {
        b.HasKey(k => k.Id);
        b.Property(k => k.KeyId).HasMaxLength(SiteKey.KeyIdMaxLength).IsCaseSensitive();
        b.HasIndex(k => k.KeyId).IsUnique();
        b.HasOne(k => k.Site).WithMany().HasForeignKey(k => k.SiteId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class WidgetConfiguration : IEntityTypeConfiguration<Widget>
{
    internal static readonly JsonSerializerOptions WidgetOptionsJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public void Configure(EntityTypeBuilder<Widget> b)
    {
        b.HasKey(w => w.Id);
        b.Property(w => w.Name).HasMaxLength(200);
        b.Property(w => w.IdentificationMode).HasConversion<string>().HasMaxLength(32);
        b.Property(w => w.Position).HasConversion<string>().HasMaxLength(16);
        b.Property(w => w.Title).HasMaxLength(100);
        b.Property(w => w.Greeting).HasMaxLength(1000);
        b.Property(w => w.AccentColor).HasMaxLength(16);
        b.Property(w => w.DefaultLocale).HasMaxLength(16);
        b.HasOne(w => w.Site).WithMany().HasForeignKey(w => w.SiteId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TelegramBot>().WithMany().HasForeignKey(w => w.TelegramBotId).OnDelete(DeleteBehavior.SetNull);
        b.Property(w => w.WhatsAppChannelId).HasColumnName("whatsapp_channel_id");
        b.HasOne<WhatsAppChannel>().WithMany().HasForeignKey(w => w.WhatsAppChannelId).OnDelete(DeleteBehavior.SetNull);
        b.Property(w => w.PublicKey).HasMaxLength(Widget.PublicKeyLength).IsCaseSensitive();
        b.HasIndex(w => w.UsedeskChannelId).IsUnique().HasFilter("usedesk_channel_id IS NOT NULL");
        // Внешний вид и поведение — один документ: читается и меняется только вместе с виджетом.
        b.Property(w => w.Options)
            .HasColumnType("nvarchar(max)")
            .HasConversion(
                o => JsonSerializer.Serialize(o, WidgetOptionsJson),
                s => JsonSerializer.Deserialize<WidgetOptions>(s, WidgetOptionsJson) ?? WidgetOptions.Default,
                new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<WidgetOptions>(
                    (x, y) => JsonSerializer.Serialize(x, WidgetOptionsJson) == JsonSerializer.Serialize(y, WidgetOptionsJson),
                    o => JsonSerializer.Serialize(o, WidgetOptionsJson).GetHashCode(),
                    o => o));
        b.HasIndex(w => w.PublicKey).IsUnique();
        b.Ignore(w => w.HasUnpublishedChanges);
    }
}

internal sealed class WidgetVersionConfiguration : IEntityTypeConfiguration<WidgetVersion>
{
    public void Configure(EntityTypeBuilder<WidgetVersion> b)
    {
        b.HasKey(v => v.Id);
        b.HasIndex(v => new { v.WidgetId, v.Version }).IsUnique();
        b.Property(v => v.SnapshotJson).HasColumnType("nvarchar(max)");
        b.Property(v => v.PublishedBy).HasMaxLength(Users.User.FullNameMaxLength);
        b.Property(v => v.Note).HasMaxLength(200);
        b.HasOne<Widget>().WithMany().HasForeignKey(v => v.WidgetId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ClientConfiguration : IEntityTypeConfiguration<Client>
{
    public void Configure(EntityTypeBuilder<Client> b)
    {
        b.HasKey(c => c.Id);
        b.Property(c => c.ExternalClientId).HasMaxLength(Client.ExternalIdMaxLength).IsCaseSensitive();
        b.Property(c => c.Locale).HasMaxLength(16);
        b.Property(c => c.DisplayName).HasMaxLength(Client.DisplayNameMaxLength);
        b.Property(c => c.Position).HasMaxLength(Client.PositionMaxLength);
        b.Property(c => c.Note).HasMaxLength(Client.NoteMaxLength);
        b.Property(c => c.AvatarKey).HasMaxLength(Client.AvatarKeyMaxLength).IsCaseSensitive();
        b.Ignore(c => c.IsAnonymous);
        // У анонимных клиентов clientId пустой, уникальность только для заполненных.
        b.HasIndex(c => new { c.SiteId, c.ExternalClientId }).IsUnique()
            .HasFilter("external_client_id IS NOT NULL");
        // Клиент Usedesk общий для компании, у нас клиент принадлежит сайту: клиент Usedesk с несколькими брендами
        // становится несколькими клиентами Relayo (docs/usedesk-migration.md, 2.10). Уникальна пара.
        b.HasIndex(c => new { c.UsedeskId, c.SiteId }).IsUnique().HasFilter("usedesk_id IS NOT NULL");
        b.HasOne<Site>().WithMany().HasForeignKey(c => c.SiteId).OnDelete(DeleteBehavior.Restrict);
        // Компания удалена — клиенты остаются без компании.
        b.HasOne<ClientCompany>().WithMany().HasForeignKey(c => c.CompanyId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(c => c.CompanyId);
    }
}

internal sealed class ClientIdentityConfiguration : IEntityTypeConfiguration<ClientIdentity>
{
    public void Configure(EntityTypeBuilder<ClientIdentity> b)
    {
        b.HasKey(i => i.Id);
        b.Property(i => i.Type).HasConversion<string>().HasMaxLength(16);
        b.Property(i => i.ExternalId).HasMaxLength(ClientIdentity.ExternalIdMaxLength).IsCaseSensitive();
        b.Property(i => i.DisplayName).HasMaxLength(ClientIdentity.DisplayNameMaxLength);
        b.HasIndex(i => new { i.Type, i.ExternalId }).IsUnique();
        b.HasIndex(i => i.ClientId);
        b.HasIndex(i => i.LinkedFromIdentityId);
        b.HasOne(i => i.Client).WithMany().HasForeignKey(i => i.ClientId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class TicketConfiguration : IEntityTypeConfiguration<Ticket>
{
    public void Configure(EntityTypeBuilder<Ticket> b)
    {
        b.HasKey(t => t.Id);
        b.Property(t => t.Number).UseIdentityColumn();
        b.HasIndex(t => t.Number).IsUnique();
        b.Property(t => t.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(t => t.LastMessagePreview).HasMaxLength(Ticket.PreviewMaxLength);
        b.Property(t => t.LastClientChannel).HasConversion<string>().HasMaxLength(16);
        b.Property(t => t.Subject).HasMaxLength(Ticket.SubjectMaxLength);
        b.Property(t => t.Source).HasConversion<string>().HasMaxLength(16);
        b.Property(t => t.SourceChannel).HasMaxLength(Ticket.SourceChannelMaxLength);
        b.Property(t => t.Priority).HasConversion<string>().HasMaxLength(16);
        b.HasOne<Users.AgentGroup>().WithMany().HasForeignKey(t => t.GroupId).OnDelete(DeleteBehavior.SetNull);
        b.Ignore(t => t.IsOpen);
        b.HasIndex(t => new { t.ClientId, t.Status });
        b.HasIndex(t => new { t.Status, t.LastMessageAt });
        b.HasOne<Client>().WithMany().HasForeignKey(t => t.ClientId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(t => t.Chats).WithOne(c => c.Ticket).HasForeignKey(c => c.TicketId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ChatConfiguration : IEntityTypeConfiguration<Chat>
{
    public void Configure(EntityTypeBuilder<Chat> b)
    {
        b.HasKey(c => c.Id);
        b.HasIndex(c => new { c.ClientId, c.LastMessageAt });
        b.HasIndex(c => c.UsedeskId).IsUnique().HasFilter("usedesk_id IS NOT NULL");
        b.Property(c => c.PageUrl).HasMaxLength(Chat.PageUrlMaxLength);
        b.HasOne<Client>().WithMany().HasForeignKey(c => c.ClientId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    private static readonly JsonSerializerOptions ButtonsJson = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<Message> b)
    {
        // Таблица секционирована по created_at, см. миграцию и MessagePartitions.
        // Ключ начинается с даты: так кластерный индекс растёт по порядку, а не вразброс по случайным id.
        b.HasKey(m => new { m.CreatedAt, m.Id });
        b.HasIndex(m => m.Id);
        b.Property(m => m.Author).HasConversion<string>().HasMaxLength(16);
        b.Property(m => m.Channel).HasConversion<string>().HasMaxLength(16);
        b.Property(m => m.Text).HasMaxLength(Message.TextMaxLength);
        b.Property(m => m.ClientMessageId).HasMaxLength(Message.ClientMessageIdMaxLength).IsCaseSensitive();
        b.Ignore(m => m.IsAutomated);
        b.Ignore(m => m.IsInternal);
        b.Property(m => m.Visibility).HasConversion<string>().HasMaxLength(16);
        // Кнопки — JSON: их немного, читаются только вместе с сообщением.
        b.Property(m => m.Buttons).HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, ButtonsJson),
                s => s == null ? null : JsonSerializer.Deserialize<List<MessageButton>>(s, ButtonsJson),
                new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<List<MessageButton>?>(
                    (x, y) => JsonSerializer.Serialize(x, ButtonsJson) == JsonSerializer.Serialize(y, ButtonsJson),
                    v => v == null ? 0 : JsonSerializer.Serialize(v, ButtonsJson).GetHashCode(),
                    v => v == null ? null : v.ToList()))
            .HasColumnName("buttons");
        // Повторный импорт из Usedesk. Таблица секционирована, поэтому индекс с датой и не уникальный:
        // уникальность проверяет импорт.
        b.HasIndex(m => new { m.UsedeskId, m.CreatedAt }).HasFilter("usedesk_id IS NOT NULL");
        b.HasIndex(m => new { m.ChatId, m.CreatedAt });
        b.HasIndex(m => new { m.VisitorIdentityId, m.CreatedAt });
        // Есть ли у сотрудника переписка (нельзя удалить учётку с историей).
        b.HasIndex(m => m.OperatorId).HasFilter("operator_id IS NOT NULL");
        b.HasOne<Chat>().WithMany().HasForeignKey(m => m.ChatId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AttachmentConfiguration : IEntityTypeConfiguration<Attachment>
{
    public void Configure(EntityTypeBuilder<Attachment> b)
    {
        b.HasKey(a => a.Id);
        b.Property(a => a.Id).ValueGeneratedNever();
        b.Property(a => a.FileName).HasMaxLength(AttachmentPolicy.FileNameMaxLength);
        b.Property(a => a.ContentType).HasMaxLength(Attachment.ContentTypeMaxLength);
        b.Property(a => a.StorageKey).HasMaxLength(Attachment.StorageKeyMaxLength).IsCaseSensitive();
        b.HasIndex(a => new { a.ChatId, a.CreatedAt });
        b.HasIndex(a => a.MessageId);
        b.HasOne<Chat>().WithMany().HasForeignKey(a => a.ChatId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TelegramBotConfiguration : IEntityTypeConfiguration<TelegramBot>
{
    public void Configure(EntityTypeBuilder<TelegramBot> b)
    {
        b.HasKey(t => t.Id);
        b.Property(t => t.Name).HasMaxLength(TelegramBot.NameMaxLength);
        b.Property(t => t.Username).HasMaxLength(TelegramBot.UsernameMaxLength);
        b.HasIndex(t => t.TelegramId).IsUnique();
        b.HasIndex(t => t.UsedeskChannelId).IsUnique().HasFilter("usedesk_channel_id IS NOT NULL");
        b.HasOne<Site>().WithMany().HasForeignKey(t => t.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class WhatsAppChannelConfiguration : IEntityTypeConfiguration<WhatsAppChannel>
{
    public void Configure(EntityTypeBuilder<WhatsAppChannel> b)
    {
        b.ToTable("whatsapp_channels");
        b.HasKey(c => c.Id);
        b.Property(c => c.Name).HasMaxLength(WhatsAppChannel.NameMaxLength);
        b.Property(c => c.Mode).HasConversion<string>().HasMaxLength(16);
        b.Property(c => c.PhoneNumber).HasMaxLength(WhatsAppChannel.PhoneMaxLength).IsCaseSensitive();
        b.Property(c => c.AccountName).HasMaxLength(WhatsAppChannel.AccountNameMaxLength);
        // Не уникален: один номер можно подключить по QR, пока где-то остался канал «только ссылка» с ним же.
        b.HasIndex(c => c.PhoneNumber);
        b.Ignore(c => c.CanRedirect);
        b.HasIndex(c => c.UsedeskChannelId).IsUnique().HasFilter("usedesk_channel_id IS NOT NULL");
        b.HasOne<Site>().WithMany().HasForeignKey(c => c.SiteId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EmailChannelConfiguration : IEntityTypeConfiguration<EmailChannel>
{
    public void Configure(EntityTypeBuilder<EmailChannel> b)
    {
        b.ToTable("email_channels");
        b.HasKey(c => c.Id);
        b.Property(c => c.Name).HasMaxLength(EmailChannel.NameMaxLength);
        b.Property(c => c.Quoting).HasConversion<string>().HasMaxLength(16);
        b.Property(c => c.LastCheckMessage).HasMaxLength(EmailChannel.CheckMessageMaxLength);
        b.Property(c => c.LastPollError).HasMaxLength(EmailChannel.CheckMessageMaxLength);
        b.HasIndex(c => c.UsedeskChannelId).IsUnique().HasFilter("usedesk_channel_id IS NOT NULL");
        b.ComplexProperty(c => c.Imap, s => MailServer(s, "imap"));
        b.ComplexProperty(c => c.Smtp, s => MailServer(s, "smtp"));
        b.HasOne<Site>().WithMany().HasForeignKey(c => c.SiteId).OnDelete(DeleteBehavior.Restrict);
    }

    /// <summary>Подключение — столбцы imap_* / smtp_* в той же таблице, как в Usedesk (company_email_channels).</summary>
    private static void MailServer(ComplexPropertyBuilder<MailServer> s, string prefix)
    {
        s.Property(m => m.Email).HasColumnName($"{prefix}_email").HasMaxLength(Core.Channels.MailServer.EmailMaxLength);
        s.Property(m => m.Host).HasColumnName($"{prefix}_host").HasMaxLength(Core.Channels.MailServer.HostMaxLength);
        s.Property(m => m.Port).HasColumnName($"{prefix}_port");
        s.Property(m => m.Security).HasColumnName($"{prefix}_security").HasConversion<string>().HasMaxLength(16);
        s.Property(m => m.Username).HasColumnName($"{prefix}_username").HasMaxLength(Core.Channels.MailServer.UsernameMaxLength);
        s.Property(m => m.ProtectedPassword).HasColumnName($"{prefix}_protected_password")
            .HasMaxLength(Core.Channels.MailServer.ProtectedPasswordMaxLength);
        s.Ignore(m => m.Login);
    }
}

internal sealed class WhatsAppLinkCodeConfiguration : IEntityTypeConfiguration<WhatsAppLinkCode>
{
    public void Configure(EntityTypeBuilder<WhatsAppLinkCode> b)
    {
        b.ToTable("whatsapp_link_codes");
        b.HasKey(c => c.Id);
        b.Property(c => c.CodeHash).HasMaxLength(64);
        b.HasIndex(c => c.CodeHash).IsUnique();
        b.HasIndex(c => c.ExpiresAt);
        b.HasOne<WhatsAppChannel>().WithMany().HasForeignKey(c => c.ChannelId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ClientIdentity>().WithMany().HasForeignKey(c => c.VisitorIdentityId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ChannelLinkTokenConfiguration : IEntityTypeConfiguration<ChannelLinkToken>
{
    public void Configure(EntityTypeBuilder<ChannelLinkToken> b)
    {
        b.HasKey(t => t.Id);
        b.Property(t => t.TokenHash).HasMaxLength(64);
        b.HasIndex(t => t.TokenHash).IsUnique();
        b.HasIndex(t => t.ExpiresAt);
        b.HasOne<TelegramBot>().WithMany().HasForeignKey(t => t.BotId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ClientIdentity>().WithMany().HasForeignKey(t => t.VisitorIdentityId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RuleConfiguration : IEntityTypeConfiguration<Rule>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<Rule> b)
    {
        b.HasKey(r => r.Id);
        b.Property(r => r.Name).HasMaxLength(Rule.NameMaxLength);
        b.Property(r => r.Description).HasMaxLength(Rule.DescriptionMaxLength);
        b.HasIndex(r => r.Position);
        b.HasIndex(r => r.UsedeskId).IsUnique().HasFilter("usedesk_id IS NOT NULL");
        // События, условия и действия — один документ: читаются и меняются только вместе.
        b.Property(r => r.Definition)
            .HasColumnType("nvarchar(max)")
            .HasConversion(
                d => JsonSerializer.Serialize(d, Json),
                s => JsonSerializer.Deserialize<RuleDefinition>(s, Json) ?? RuleDefinition.Empty);
    }
}

internal sealed class RuleDistributionCursorConfiguration : IEntityTypeConfiguration<RuleDistributionCursor>
{
    public void Configure(EntityTypeBuilder<RuleDistributionCursor> b)
    {
        b.HasKey(c => c.RuleId);
        b.HasOne<Rule>().WithMany().HasForeignKey(c => c.RuleId).OnDelete(DeleteBehavior.Cascade);
        // Сотрудник удалён — круг начнётся сначала.
        b.HasOne<Users.User>().WithMany().HasForeignKey(c => c.LastUserId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class RuleRevisionConfiguration : IEntityTypeConfiguration<RuleRevision>
{
    public void Configure(EntityTypeBuilder<RuleRevision> b)
    {
        b.HasKey(r => r.Id);
        b.Property(r => r.UserName).HasMaxLength(Users.User.FullNameMaxLength);
        b.Property(r => r.Summary).HasMaxLength(RuleRevision.SummaryMaxLength);
        b.HasIndex(r => new { r.RuleId, r.CreatedAt });
        b.HasOne<Rule>().WithMany().HasForeignKey(r => r.RuleId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Users.User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class RuleExecutionConfiguration : IEntityTypeConfiguration<RuleExecution>
{
    public void Configure(EntityTypeBuilder<RuleExecution> b)
    {
        b.HasKey(e => e.Id);
        b.Property(e => e.RuleName).HasMaxLength(Rule.NameMaxLength);
        b.Property(e => e.Trigger).HasMaxLength(64);
        b.Property(e => e.Details).HasMaxLength(RuleExecution.DetailsMaxLength);
        b.HasIndex(e => e.CreatedAt);
        // Лимит автоответов считается по тикету за последний час.
        b.HasIndex(e => new { e.TicketId, e.CreatedAt });
    }
}

internal sealed class UsedeskConnectionConfiguration : IEntityTypeConfiguration<UsedeskConnection>
{
    public void Configure(EntityTypeBuilder<UsedeskConnection> b)
    {
        b.ToTable("usedesk_connection");
        b.HasKey(c => c.Id);
        b.Property(c => c.Id).ValueGeneratedNever();
        b.Property(c => c.Host).HasMaxLength(UsedeskConnection.HostMaxLength);
        b.Property(c => c.Database).HasMaxLength(UsedeskConnection.DatabaseMaxLength);
        b.Property(c => c.Username).HasMaxLength(UsedeskConnection.UsernameMaxLength);
        b.Property(c => c.ProtectedPassword).HasMaxLength(1024);
        b.Property(c => c.LastCheckMessage).HasMaxLength(UsedeskConnection.CheckMessageMaxLength);
        b.Ignore(c => c.IsConfigured);
    }
}

internal sealed class TicketFieldConfiguration : IEntityTypeConfiguration<Fields.TicketField>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<Fields.TicketField> b)
    {
        b.HasKey(f => f.Id);
        b.Property(f => f.Name).HasMaxLength(Fields.TicketField.NameMaxLength);
        b.Property(f => f.Type).HasConversion<string>().HasMaxLength(16);
        b.HasIndex(f => f.Position);
        b.HasIndex(f => f.UsedeskId).IsUnique().HasFilter("usedesk_id IS NOT NULL");
        // Группы, которым доступно поле, — JSON-массив, как группы сотрудника.
        b.PrimitiveCollection(f => f.AgentGroupIds);
        // Ссылка на родителя без каскада: SQL Server не разрешает каскад по ссылке таблицы на саму себя.
        b.HasOne<Fields.TicketField>().WithMany().HasForeignKey(f => f.ParentFieldId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(f => f.Options).WithOne().HasForeignKey(o => o.FieldId).OnDelete(DeleteBehavior.Cascade);
        // Условия показа — один документ, как условия правил.
        b.Property(f => f.Conditions)
            .HasColumnType("nvarchar(max)")
            .HasConversion(
                c => JsonSerializer.Serialize(c, Json),
                s => JsonSerializer.Deserialize<Fields.TicketFieldConditions>(s, Json) ?? Fields.TicketFieldConditions.None);
    }
}

internal sealed class TicketFieldOptionConfiguration : IEntityTypeConfiguration<Fields.TicketFieldOption>
{
    public void Configure(EntityTypeBuilder<Fields.TicketFieldOption> b)
    {
        b.HasKey(o => o.Id);
        b.Property(o => o.Name).HasMaxLength(Fields.TicketFieldOption.NameMaxLength);
        b.HasIndex(o => new { o.FieldId, o.Position });
        b.HasIndex(o => o.UsedeskId).IsUnique().HasFilter("usedesk_id IS NOT NULL");
    }
}

internal sealed class TicketFieldValueConfiguration : IEntityTypeConfiguration<Fields.TicketFieldValue>
{
    public void Configure(EntityTypeBuilder<Fields.TicketFieldValue> b)
    {
        b.HasKey(v => v.Id);
        b.Property(v => v.Text).HasMaxLength(Fields.TicketFieldValue.TextMaxLength);
        b.Ignore(v => v.AsString);
        b.HasIndex(v => new { v.TicketId, v.FieldId }).IsUnique();
        // Для фильтров списка тикетов и отчётов по полям.
        b.HasIndex(v => new { v.FieldId, v.OptionId });
        b.HasOne<Ticket>().WithMany().HasForeignKey(v => v.TicketId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Fields.TicketField>().WithMany().HasForeignKey(v => v.FieldId).OnDelete(DeleteBehavior.Cascade);
        // Вариант удаляется только без значений у тикетов (иначе помечается удалённым), поэтому без каскада.
        b.HasOne<Fields.TicketFieldOption>().WithMany().HasForeignKey(v => v.OptionId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class TagConfiguration : IEntityTypeConfiguration<Tags.Tag>
{
    public void Configure(EntityTypeBuilder<Tags.Tag> b)
    {
        b.HasKey(t => t.Id);
        b.Property(t => t.Name).HasMaxLength(Tags.Tag.NameMaxLength);
        // Без учёта регистра (сопоставление по умолчанию): «Оплата» и «оплата» — один тег, как в Usedesk.
        b.HasIndex(t => t.Name).IsUnique();
    }
}

internal sealed class TicketTagConfiguration : IEntityTypeConfiguration<Tags.TicketTag>
{
    public void Configure(EntityTypeBuilder<Tags.TicketTag> b)
    {
        b.HasKey(t => new { t.TicketId, t.TagId });
        // Фильтр списка тикетов по тегу и подсчёт тикетов у тега.
        b.HasIndex(t => new { t.TagId, t.TicketId });
        b.HasOne<Ticket>().WithMany().HasForeignKey(t => t.TicketId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Tags.Tag>().WithMany().HasForeignKey(t => t.TagId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SlaPolicyConfiguration : IEntityTypeConfiguration<Sla.SlaPolicy>
{
    public void Configure(EntityTypeBuilder<Sla.SlaPolicy> b)
    {
        b.HasKey(p => p.Id);
        b.Property(p => p.Name).HasMaxLength(Sla.SlaPolicy.NameMaxLength);
        b.Property(p => p.Targets).HasConversion(JsonValue<List<Sla.SlaTarget>>.Converter!, JsonValue<List<Sla.SlaTarget>>.Comparer!);
        b.HasIndex(p => p.UsedeskId).IsUnique().HasFilter("usedesk_id IS NOT NULL");
    }
}

internal sealed class TicketSlaTimerConfiguration : IEntityTypeConfiguration<Sla.TicketSlaTimer>
{
    public void Configure(EntityTypeBuilder<Sla.TicketSlaTimer> b)
    {
        b.HasKey(t => t.Id);
        b.Property(t => t.Metric).HasConversion<string>().HasMaxLength(16);
        // Один срок на метрику тикета.
        b.HasIndex(t => new { t.TicketId, t.Metric }).IsUnique();
        // Фильтр «SLA нарушено» и сортировка по сроку.
        b.HasIndex(t => t.DueAt);
        b.HasIndex(t => t.PolicyId);
        b.HasOne<Ticket>().WithMany().HasForeignKey(t => t.TicketId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TicketSlaResultConfiguration : IEntityTypeConfiguration<Sla.TicketSlaResult>
{
    public void Configure(EntityTypeBuilder<Sla.TicketSlaResult> b)
    {
        b.HasKey(r => r.Id);
        b.Property(r => r.Metric).HasConversion<string>().HasMaxLength(16);
        b.HasIndex(r => new { r.TicketId, r.CompletedAt });
        // Отчёты SLA за период.
        b.HasIndex(r => new { r.CompletedAt, r.Metric });
        b.HasIndex(r => r.UsedeskId).IsUnique().HasFilter("usedesk_id IS NOT NULL");
        b.HasOne<Ticket>().WithMany().HasForeignKey(r => r.TicketId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AgentNotificationConfiguration : IEntityTypeConfiguration<Notifications.AgentNotification>
{
    public void Configure(EntityTypeBuilder<Notifications.AgentNotification> b)
    {
        b.HasKey(n => n.Id);
        b.Property(n => n.Text).HasMaxLength(Notifications.AgentNotification.TextMaxLength);
        b.Property(n => n.Source).HasMaxLength(Notifications.AgentNotification.SourceMaxLength);
        // Колокольчик: последние уведомления сотрудника и непрочитанные.
        b.HasIndex(n => new { n.UserId, n.CreatedAt });
        b.HasIndex(n => new { n.UserId, n.ReadAt });
        b.HasOne<Users.User>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Ticket>().WithMany().HasForeignKey(n => n.TicketId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ClientCompanyConfiguration : IEntityTypeConfiguration<ClientCompany>
{
    public void Configure(EntityTypeBuilder<ClientCompany> b)
    {
        b.HasKey(c => c.Id);
        b.Property(c => c.Name).HasMaxLength(ClientCompany.NameMaxLength);
        b.Property(c => c.Domains).HasConversion(JsonValue<List<string>>.Converter!, JsonValue<List<string>>.Comparer!)
            .HasColumnType("nvarchar(max)");
        b.Property(c => c.Phone).HasMaxLength(ClientCompany.FieldMaxLength);
        b.Property(c => c.Country).HasMaxLength(ClientCompany.FieldMaxLength);
        b.Property(c => c.City).HasMaxLength(ClientCompany.FieldMaxLength);
        b.Property(c => c.Address).HasMaxLength(ClientCompany.FieldMaxLength);
        b.Property(c => c.Note).HasMaxLength(ClientCompany.NoteMaxLength);
        b.Property(c => c.AvatarKey).HasMaxLength(Client.AvatarKeyMaxLength).IsCaseSensitive();
        b.HasIndex(c => c.Name);
        b.HasIndex(c => c.UsedeskId).IsUnique().HasFilter("usedesk_id IS NOT NULL");
    }
}

internal sealed class EmailMessageConfiguration : IEntityTypeConfiguration<EmailMessage>
{
    public void Configure(EntityTypeBuilder<EmailMessage> b)
    {
        b.HasKey(m => m.Id);
        b.Property(m => m.Direction).HasConversion<string>().HasMaxLength(16);
        b.Property(m => m.HeaderMessageId).HasMaxLength(EmailMessage.HeaderMaxLength);
        b.Property(m => m.HeaderHash).HasMaxLength(64).IsFixedLength().IsCaseSensitive();
        b.Property(m => m.InReplyTo).HasMaxLength(EmailMessage.HeaderMaxLength);
        b.Property(m => m.From).HasMaxLength(EmailMessage.AddressesMaxLength);
        b.Property(m => m.To).HasMaxLength(EmailMessage.AddressesMaxLength);
        b.Property(m => m.Cc).HasMaxLength(EmailMessage.AddressesMaxLength);
        b.Property(m => m.Subject).HasMaxLength(EmailMessage.HeaderMaxLength);
        // Повтор письма в ящике — то же письмо; цепочки ищутся по Message-ID на любом ящике.
        b.HasIndex(m => new { m.ChannelId, m.HeaderHash }).IsUnique();
        b.HasIndex(m => m.HeaderHash);
        b.HasIndex(m => m.TicketId);
        b.HasIndex(m => m.MessageId);
        b.HasOne<Ticket>().WithMany().HasForeignKey(m => m.TicketId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<EmailChannel>().WithMany().HasForeignKey(m => m.ChannelId).OnDelete(DeleteBehavior.Restrict);
    }
}
