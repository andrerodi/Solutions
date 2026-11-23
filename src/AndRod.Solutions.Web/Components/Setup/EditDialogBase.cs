using AndRod.Solutions.Web.Setup;
using Ardalis.Result;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace AndRod.Solutions.Web.Components.Setup;

/// <summary>
/// A dialog that creates or edits one thing: shows progress while it loads, saves, and closes once saved or shows
/// why not. Its markup goes into an <see cref="EditDialogFrame"/>.
/// </summary>
public abstract class EditDialogBase : ComponentBase
{
    [CascadingParameter]
    private IMudDialogInstance MudDialog { get; set; } = default!;

    /// <summary>Whether the dialog is still loading what it edits; set to <c>false</c> once loaded.</summary>
    protected bool IsLoading { get; set; } = true;

    protected bool IsSaving { get; private set; }

    /// <summary>Why loading or saving failed, or <c>null</c>.</summary>
    protected IReadOnlyList<string>? Errors { get; set; }

    /// <summary>Saves with <paramref name="save"/>, and closes the dialog if that succeeded or shows why not.</summary>
    protected async Task SaveAndCloseAsync(Func<Task<Ardalis.Result.IResult>> save)
    {
        IsSaving = true;
        Errors = null;

        try
        {
            Ardalis.Result.IResult saved = await save();

            if (saved.Status == ResultStatus.Ok)
            {
                MudDialog.Close(DialogResult.Ok(true));
                return;
            }

            Errors = ResultMessages.Of(saved);
        }
        finally
        {
            IsSaving = false;
        }
    }
}
