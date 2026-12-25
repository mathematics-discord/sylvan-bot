using SylvanBot.Application.Features.WorkingHours;

namespace SylvanBot.Tests.Features.WorkingHours;

[TestFixture]
public sealed class WorkingHoursConfigurationTests
{
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void DesiredPingRole_GlobalDisable_LeavesEligibleMembersInControl(bool scheduled, bool active)
    {
        WorkingHoursSettings settings = new WorkingHoursSettings { Enabled = false };
        settings.DesiredPingRole(eligible: true, scheduleEnabled: scheduled, active: active).HasValue.ShouldBeFalse();
    }

    [Test]
    public void SetPingRole_RejectsEveryoneAndChangesWhileEnabled()
    {
        WorkingHoursSettings settings = new WorkingHoursSettings { GuildId = 123 };
        Should.Throw<BotCommandException>(() => settings.SetPingRole(123));
        settings.SetPingRole(10);
        settings.Enabled = true;
        Should.Throw<BotCommandException>(() => settings.SetPingRole(11));
        settings.PingRoleId.ShouldBe(10UL);
    }

    [Test]
    public void DesiredPingRole_ReenabledGuild_ResumesSavedScheduleAtCurrentTime()
    {
        // Arrange
        WorkingHoursSettings settings = new WorkingHoursSettings { Enabled = false };
        WorkingHoursPreference preference = new WorkingHoursPreference(guildId: 123, memberId: 456);
        preference.EnableSchedule(WorkingHoursTimeParser.Parse("09:00:00Z", "17:00:00Z", timezone: null));
        DateTimeOffset now = new DateTimeOffset(year: 2026, month: 10, day: 28, hour: 18, minute: 0, second: 0, offset: TimeSpan.Zero);
        bool active = preference.Window!.IsActive(now);

        // Act / Assert
        settings.DesiredPingRole(eligible: true, scheduleEnabled: preference.Enabled, active: active)
            .HasValue.ShouldBeFalse();

        preference.Enabled.ShouldBeTrue();
        settings.Enabled = true;

        settings.DesiredPingRole(eligible: true, scheduleEnabled: preference.Enabled, active: active)
            .ShouldBe(new Optional<bool>(false));
    }

    [Test]
    public void DisableSchedule_ConfirmedLoss_RetainsWindowWithoutReactivatingOnReappointment()
    {
        // Arrange
        WorkingHoursPreference preference = new WorkingHoursPreference(guildId: 123, memberId: 456);
        preference.EnableSchedule(WorkingHoursTimeParser.Parse("22:00:00.123456789Z", "07:00:00Z", timezone: null));

        // Act
        preference.DisableSchedule();

        // Assert
        preference.Enabled.ShouldBeFalse();
        preference.Window!.StartText.ShouldBe("22:00:00.123456789");
        WorkingHoursSettings settings = new WorkingHoursSettings { Enabled = true };

        settings.DesiredPingRole(eligible: true, scheduleEnabled: preference.Enabled, active: false).HasValue.ShouldBeFalse();
    }
}