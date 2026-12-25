using SylvanBot.Application.Features.Tickets;

namespace SylvanBot.Tests.Features.Tickets;

public sealed class TicketPublicationRoutingTests
{
    [Test]
    public void PublicationChannel_ExistingPost_PreservesItsChannel()
    {
        // Arrange
        Ticket ticket = new Ticket();
        ticket.Publications.Add(new TicketPublication { ChannelId = 10, MessageId = 100, Removed = true });
        TicketConfiguration configuration = new TicketConfiguration { DestinationChannelId = 20 };

        // Act
        ulong channel = configuration.PublicationChannel(ticket);

        // Assert
        channel.ShouldBe(10UL);
        configuration.PublicationChannel(new Ticket()).ShouldBe(20UL);
    }
}