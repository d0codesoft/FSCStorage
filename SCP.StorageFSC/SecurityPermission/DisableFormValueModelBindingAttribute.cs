// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace SCP.StorageFSC.SecurityPermission;

/// <summary>Prevents MVC value providers from consuming a protected upload body.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class DisableFormValueModelBindingAttribute : Attribute, IResourceFilter
{
    /// <summary>
    /// Removes form value providers so the endpoint can stream multipart data directly.
    /// </summary>
    /// <param name="context">Resource context whose value provider factories are updated.</param>
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var factories = context.ValueProviderFactories;
        for (var i = factories.Count - 1; i >= 0; i--)
            if (factories[i] is FormValueProviderFactory or JQueryFormValueProviderFactory or FormFileValueProviderFactory)
                factories.RemoveAt(i);
    }

    /// <summary>
    /// Leaves the completed resource result as supplied by the pipeline.
    /// </summary>
    /// <param name="context">Context of the completed resource execution.</param>
    public void OnResourceExecuted(ResourceExecutedContext context) { }
}
