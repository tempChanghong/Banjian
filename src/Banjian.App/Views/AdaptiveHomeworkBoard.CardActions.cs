using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    private const int CardActionSize = 44;

    private readonly record struct CardActions(bool CanEdit, bool HasHistory, double Inset)
    {
        public int Width => CardActionSize * ((CanEdit ? 1 : 0) + (HasHistory ? 1 : 0));
    }

    private sealed class HomeworkCardButton(CardActions actions, bool preview) : Button
    {
        protected override Type StyleKeyOverride => typeof(Button);
        public required CardSpec Spec { get; init; }
        public bool IsExcerpt { get; } = preview;
        public bool StackedDeadline { get; init; }
        public double ActionTop { get; init; }
        public CardActions Actions { get; } = actions;
        public Grid? ActionSurface { get; set; }
    }

    private static Control ReserveCardActions(Control? content, double actionsWidth, double actionsHeight)
    {
        if (actionsWidth <= 0 && content is not null) return content;
        var header = new Grid { MinHeight = actionsHeight };
        header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        header.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(actionsWidth)));
        if (content is not null) header.Children.Add(content);
        return header;
    }

    private Control AttachCardActions(Button primary, double topInset)
    {
        if (primary is not HomeworkCardButton { Actions: { Width: > 0 } actions } cardButton ||
            primary.CommandParameter is not BoardCard card) return primary;
        if (cardButton.ActionSurface is { } attached) return attached;

        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, topInset + cardButton.ActionTop, actions.Inset, 0)
        };
        if (actions.CanEdit) tools.Children.Add(MakeCardAction(card, edit: true));
        if (actions.HasHistory) tools.Children.Add(MakeCardAction(card, edit: false));
        return cardButton.ActionSurface = new Grid { Children = { primary, tools } };
    }

    private Button MakeCardAction(BoardCard card, bool edit)
    {
        string action = edit ? "修改作业" : "历史版本";
        string target = string.IsNullOrWhiteSpace(card.Group) ? card.Subject : $"{card.Subject} · {card.Group}";
        int number = _model!.PublicationNumber(card);
        if (number > 0) target += $" · 第 {number} 条";
        var icon = new ClassroomIcon { Data = edit ? ClassroomIcon.EditAssignment : ClassroomIcon.HomeworkHistory };
        var button = new Button
        {
            Classes = { "classroom-action", "quiet", "homework-card-action" },
            Width = CardActionSize,
            Height = CardActionSize,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Command = edit ? _model!.OpenCardCommand : _model!.OpenHomeworkHistoryCommand,
            CommandParameter = card,
            Content = icon
        };
        icon.Bind(ClassroomIcon.ForegroundProperty, button.GetObservable(Button.ForegroundProperty));
        AutomationProperties.SetAutomationId(button, edit ? "HomeworkEditAction" : "HomeworkHistoryAction");
        AutomationProperties.SetName(button, $"{action} · {target}");
        ToolTip.SetTip(button, number > 0 ? $"{action} · {target}" : action);
        return button;
    }
}
