using AndRod.Solutions.Web.Components.Setup;
using Ardalis.Result;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace AndRod.Solutions.Web.Setup;

/// <summary>How the pages open the create, edit and delete dialogs.</summary>
public static class SetupDialogs
{
    /// <summary>The options of these dialogs.</summary>
    public static DialogOptions Options(MaxWidth maxWidth = MaxWidth.Small) =>
        new()
        {
            MaxWidth = maxWidth,
            FullWidth = true,
            CloseButton = true,
            CloseOnEscapeKey = true,
            BackdropClick = false,
        };

    /// <summary>Shows a dialog and waits until it is closed.</summary>
    /// <returns><c>true</c> if it was closed with OK, e.g. saved; <c>false</c> if cancelled.</returns>
    public static async Task<bool> ShowAndWaitAsync<TDialog>(
        this IDialogService dialogService,
        string title,
        DialogParameters<TDialog> parameters,
        MaxWidth maxWidth = MaxWidth.Small
    )
        where TDialog : IComponent
    {
        IDialogReference dialog = await dialogService.ShowAsync<TDialog>(title, parameters, Options(maxWidth));

        return await dialog.Result is { Canceled: false };
    }

    /// <summary>Asks whether to delete <paramref name="name"/>, and deletes it if so.</summary>
    /// <param name="what">What is deleted, e.g. <c>data source</c>.</param>
    /// <returns><c>true</c> if it was deleted.</returns>
    public static Task<bool> ConfirmDeleteAsync(
        this IDialogService dialogService,
        string what,
        string name,
        Func<Task<Result>> delete
    ) =>
        dialogService.ShowAndWaitAsync(
            $"Delete {what}",
            new DialogParameters<ConfirmDeleteDialog>
            {
                { x => x.What, what },
                { x => x.Name, name },
                { x => x.Delete, delete },
            },
            MaxWidth.ExtraSmall
        );
}
