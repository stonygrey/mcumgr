// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive.Disposables;
using System.Windows.Input;

using Microsoft.AspNetCore.Components;

using ReactiveUI.Reactive;

namespace StonyGrey.McuMgr.Sample.Components;

/// <summary>
/// A page that draws view models. Blazor draws a component again after one
/// of its own handlers runs. A view model changes at other times, when a
/// service publishes, so the page asks to be drawn again on each change of
/// what it watches.
/// </summary>
public abstract class ViewComponent : ComponentBase, IDisposable
{
    private readonly CompositeDisposable _watched = [];

    /// <summary>Draws the page again when a property of <paramref name="viewModel"/> changes.</summary>
    protected void Watch(ReactiveObject viewModel) => Watch(viewModel.Changed);

    /// <summary>Draws the page again on each value of <paramref name="source"/>.</summary>
    protected void Watch<T>(IObservable<T> source)
        => _watched.Add(source.Subscribe(_ => InvokeAsync(StateHasChanged)));

    /// <summary>Whether a command can run now, for a button's disabled state.</summary>
    protected static bool Disabled(ICommand command) => !command.CanExecute(null);

    public void Dispose() => _watched.Dispose();
}
