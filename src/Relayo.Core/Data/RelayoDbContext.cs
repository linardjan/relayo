using Microsoft.EntityFrameworkCore;
using Relayo.Core.Auth;
using Relayo.Core.Automation;
using Relayo.Core.Channels;
using Relayo.Core.Clients;
using Relayo.Core.Conversations;
using Relayo.Core.Directory;
using Relayo.Core.Files;
using Relayo.Core.Sites;
using Relayo.Core.Users;

namespace Relayo.Core.Data;

public sealed class RelayoDbContext(DbContextOptions<RelayoDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<AgentGroup> AgentGroups => Set<AgentGroup>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<Site> Sites => Set<Site>();

    public DbSet<SiteKey> SiteKeys => Set<SiteKey>();

    public DbSet<Widget> Widgets => Set<Widget>();

    public DbSet<WidgetVersion> WidgetVersions => Set<WidgetVersion>();

    public DbSet<Client> Clients => Set<Client>();

    public DbSet<ClientIdentity> ClientIdentities => Set<ClientIdentity>();

    public DbSet<Ticket> Tickets => Set<Ticket>();

    public DbSet<Chat> Chats => Set<Chat>();

    public DbSet<Message> Messages => Set<Message>();

    public DbSet<Attachment> Attachments => Set<Attachment>();

    public DbSet<TelegramBot> TelegramBots => Set<TelegramBot>();

    public DbSet<WhatsAppChannel> WhatsAppChannels => Set<WhatsAppChannel>();

    public DbSet<WhatsAppLinkCode> WhatsAppLinkCodes => Set<WhatsAppLinkCode>();

    public DbSet<EmailChannel> EmailChannels => Set<EmailChannel>();

    public DbSet<Usedesk.UsedeskConnection> UsedeskConnections => Set<Usedesk.UsedeskConnection>();

    public DbSet<ChannelLinkToken> ChannelLinkTokens => Set<ChannelLinkToken>();

    public DbSet<LdapSettings> LdapSettings => Set<LdapSettings>();

    public DbSet<Company.CompanySettings> CompanySettings => Set<Company.CompanySettings>();

    public DbSet<Rule> Rules => Set<Rule>();

    public DbSet<RuleRevision> RuleRevisions => Set<RuleRevision>();

    public DbSet<RuleExecution> RuleExecutions => Set<RuleExecution>();

    public DbSet<RuleDistributionCursor> RuleDistributionCursors => Set<RuleDistributionCursor>();

    public DbSet<Fields.TicketField> TicketFields => Set<Fields.TicketField>();

    public DbSet<Fields.TicketFieldOption> TicketFieldOptions => Set<Fields.TicketFieldOption>();

    public DbSet<Fields.TicketFieldValue> TicketFieldValues => Set<Fields.TicketFieldValue>();

    public DbSet<Tags.Tag> Tags => Set<Tags.Tag>();

    public DbSet<Tags.TicketTag> TicketTags => Set<Tags.TicketTag>();

    public DbSet<Sla.SlaPolicy> SlaPolicies => Set<Sla.SlaPolicy>();

    public DbSet<Sla.TicketSlaTimer> TicketSlaTimers => Set<Sla.TicketSlaTimer>();

    public DbSet<Sla.TicketSlaResult> TicketSlaResults => Set<Sla.TicketSlaResult>();

    public DbSet<Notifications.AgentNotification> AgentNotifications => Set<Notifications.AgentNotification>();

    public DbSet<ClientCompany> ClientCompanies => Set<ClientCompany>();

    public DbSet<EmailMessage> EmailMessages => Set<EmailMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(RelayoDbContext).Assembly);
}
