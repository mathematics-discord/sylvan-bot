using SylvanBot.Application.Features.WorkingHours;

namespace SylvanBot.Features.WorkingHours;

internal static class WorkingHoursPresentation
{
    public static (bool Apply, string Message) ManualRoleChange(
        string role,
        bool add,
        bool hasRole,
        bool eligible,
        WorkingHoursWindow? window,
        DateTimeOffset now)
    {
        if (hasRole == add)
            return (false, add ? $"You already have {role}." : $"You don?t have {role}.");

        if (add && !eligible)
            return (false, $"You need Timeout Members to receive {role}.");

        var message = add ? $"{role} added." : $"{role} removed.";

        if (window is null)
            return (true, message);

        if (window.IsActive(now) != add)
            return (false, $"Disable Working Hours with `/working-hours enable:False` before using `/mod {(add ? "on" : "off")}`.");

        var timestamp = window.NextChange(now).ToUnixTimeSeconds();

        message += add
            ? $" The role will be removed at the end of your current working-hours interval <t:{timestamp}:R>."
              + " Disable Working Hours to keep the role."
            : $" You will receive the role again at the start of your next working-hours interval <t:{timestamp}:R>."
              + " Disable Working Hours to keep the role removed.";

        return (true, message);
    }
}