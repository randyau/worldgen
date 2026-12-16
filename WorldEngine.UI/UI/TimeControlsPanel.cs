using Myra.Graphics2D.UI;
using WorldEngine.Sim.Commands;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.World;
using WorldEngine.UI.UI.Kit;
using WorldEngine.UI.UI.Theme;

namespace WorldEngine.UI.UI;

// MAP: Top toolbar: speed buttons, year/season label.
public sealed class TimeControlsPanel
{
    public readonly HorizontalStackPanel Root;
    private readonly Label _timeLabel;
    private readonly WeButton _stepBtn;
    private readonly Dictionary<SimSpeed, WeButton> _speedButtons = new();

    public TimeControlsPanel(CommandQueue queue)
    {
        _timeLabel  = new Label { Text = "Year 1 — Spring" };
        _stepBtn    = new WeButton("Step", () => queue.Enqueue(new StepOneTick())) { Enabled = false };
        Tooltip.Attach(_stepBtn.Root, "Advance one tick (available while paused)");

        var speeds = new (string label, SimSpeed speed)[]
        {
            ("Pause", SimSpeed.Paused), ("Slow", SimSpeed.Slow),
            ("Normal", SimSpeed.Normal), ("Fast", SimSpeed.Fast),
            ("Fastest", SimSpeed.Ultrafast)
        };

        Root = new HorizontalStackPanel { Spacing = UiTheme.PanelSpacing };
        foreach (var (label, speed) in speeds)
        {
            var captured = speed;
            var btn = new WeButton(label, () => queue.Enqueue(new SetSimSpeed(captured)));
            _speedButtons[speed] = btn;
            Root.Widgets.Add(btn.Root);
        }
        Root.Widgets.Add(_timeLabel);
        Root.Widgets.Add(_stepBtn.Root);
    }

    public void Update(WorldSnapshot snapshot)
    {
        _timeLabel.Text = $"Year {snapshot.CurrentYear} — {snapshot.CurrentSeason}";
        _stepBtn.Enabled = snapshot.IsPaused;
        var active = snapshot.IsPaused ? SimSpeed.Paused : snapshot.CurrentSpeed;
        foreach (var (speed, button) in _speedButtons)
            button.Active = speed == active;
    }
}
