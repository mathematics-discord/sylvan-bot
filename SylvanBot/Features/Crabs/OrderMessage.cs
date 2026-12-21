using SylvanBot.Application.Features.Crabs;

namespace SylvanBot.Features.Crabs;

internal static class OrderMessage
{
    // Keep LF line breaks identical on Windows and in the Linux image.
    internal static readonly string Text = """
                                           # The Naval Establishment and Reserve Act
                                           -# COVERT RESPONSE AND BOARDING SERVICE · ADMIRALTY ORDER Nº 02

                                           Following an exhaustive review of naval expenditure, the Admiralty has discovered that it has been maintaining a standing force of five thousand commissioned officers.

                                           The Admiralty has been unable to establish who authorised this.

                                           **BE IT THEREFORE ENACTED**, by the Admiral of the Fleet, by and with the advice and consent of the officers presently standing behind the Admiral of the Fleet, as follows.

                                           ### I. Of the Establishment
                                           The Active Navy shall comprise no fewer than two hundred officers. All officers bearing a name, all who have sailed on at least three expeditions, and all who have at any time held supreme command shall retain their places on the Active List.

                                           The remaining vacancies shall be filled in order of service number.

                                           ### II. Of the Reserve
                                           All other officers shall be transferred to the Naval Reserve, retaining their service numbers, decorations, records of service and outstanding grievances.

                                           They shall be recalled in order of service number as the Navy requires. Provision shall be made for their seniority upon return. No voyage shall be entered in a service book unless the officer concerned was actually there.

                                           ### III. Of the Watch
                                           An unnamed officer shall be presented for naming at a Service Inspection whenever one is available and the inspecting member is entitled to name them.

                                           Every officer so named shall immediately take the watch and shall keep it until another is named.

                                           ### IV. Of the Flag
                                           The Admiral of the Fleet may henceforth take personal command of any expedition, however small. Wherever the Admiral's flag flies, the expedition shall be styled **Grand**.

                                           The Admiralty has received representations concerning the dignity of the office.

                                           The Admiral has requested the little boat.

                                           ### V. Of Distinction
                                           The greater number of crabs shall always prevail. Where numbers are equal, the Admiralty shall consider how extraordinary a force was assembled from the Navy then in service. For this purpose one hundred thousand hypothetical expeditions shall be dispatched.

                                           No hypothetical officer shall be entitled to pay.

                                           ### VI. Of the Public Record
                                           All personal records shall stand. The officer keeping the watch shall be named in *The Admiralty Gazette*. Subscriptions may be obtained at the foot of each issue, free of charge.

                                           This Act comes into force forthwith. The Admiral of the Fleet remains in office.

                                           **The Admiralty wishes to categorically deny that this constitutes a coup.**
                                           """.ReplaceLineEndings("\n");

    internal static MessageComponent Build(int marker)
    {
        ContainerBuilder card = new ContainerBuilder()
            .WithAccentColor(Color.Gold)
            .WithTextDisplay(Text, marker);

        return new ComponentBuilderV2(card).Build();
    }

    internal static bool Matches(IMessage message, Proclamation attempt)
    {
        const MessageFlags required = MessageFlags.ComponentsV2 | MessageFlags.SuppressNotification;

        if (!CrabBoardMessage.Owned(message, Proclamation.Guild, attempt.Channel, Proclamation.Sylvan)
            || message.Id <= attempt.After
            || message.Flags?.HasFlag(required) != true)
            return false;

        if (message.Components.Count != 1
            || message.Components.First() is not ContainerComponent container
            || container.Components.Count != 1
            || container.Components.First() is not TextDisplayComponent display)
            return false;

        return display.Id == attempt.Marker && string.Equals(display.Content, Text, StringComparison.Ordinal);
    }
}