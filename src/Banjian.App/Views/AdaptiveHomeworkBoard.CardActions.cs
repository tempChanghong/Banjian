using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    private const int CardActionSize = 44;

    private readonly record struct CardActions(bool CanEdit, bool HasHistory, bool ShowReader, double Inset)
    {
        public int Width => CardActionSize * ((CanEdit ? 1 : 0) + (HasHistory ? 1 : 0) + (ShowReader ? 1 : 0));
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
        if (actions.ShowReader) tools.Children.Add(MakeCardAction(card, CardAction.Read, cardButton.IsExcerpt));
        if (actions.CanEdit) tools.Children.Add(MakeCardAction(card, CardAction.Edit));
        if (actions.HasHistory) tools.Children.Add(MakeCardAction(card, CardAction.History));
        return cardButton.ActionSurface = new Grid { Children = { primary, tools } };
    }

    private enum CardAction { Read, Edit, History }

    private Button MakeCardAction(BoardCard card, CardAction kind, bool excerpt = false)
    {
        var (action, command, id) = kind switch
        {
            CardAction.Read => ("阅读全文", _model!.OpenDetailCommand, "HomeworkReadAction"),
            CardAction.Edit => ("修改作业", _model!.OpenCardCommand, "HomeworkEditAction"),
            _ => ("历史版本", _model!.OpenHomeworkHistoryCommand, "HomeworkHistoryAction")
        };
        string target = string.IsNullOrWhiteSpace(card.Group) ? card.Subject : $"{card.Subject} · {card.Group}";
        int number = _model!.PublicationNumber(card);
        if (number > 0) target += $" · 第 {number} 条";
        var icon = kind == CardAction.Read ? null : new ClassroomIcon
            { Data = kind == CardAction.Edit ? ClassroomIcon.EditAssignment : ClassroomIcon.HomeworkHistory };
        var button = new Button
        {
            Classes = { "classroom-action", "quiet", "homework-card-action" },
            Width = CardActionSize,
            Height = CardActionSize,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Command = command,
            CommandParameter = card,
            Content = icon is null ? Label("全文", 15, excerpt ? Gold : Muted, Avalonia.Media.FontWeight.SemiBold) : icon
        };
        icon?.Bind(ClassroomIcon.ForegroundProperty, button.GetObservable(Button.ForegroundProperty));
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, $"{action} · {target}");
        ToolTip.SetTip(button, number > 0 ? $"{action} · {target}" : action);
        return button;
    }
}
