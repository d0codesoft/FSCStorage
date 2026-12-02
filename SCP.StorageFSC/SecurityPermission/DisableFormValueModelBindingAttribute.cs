using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace SCP.StorageFSC.SecurityPermission;

/// <summary>Prevents MVC value providers from consuming a protected upload body.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class DisableFormValueModelBindingAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var factories = context.ValueProviderFactories;
        for (var i = factories.Count - 1; i >= 0; i--)
            if (factories[i] is FormValueProviderFactory or JQueryFormValueProviderFactory or FormFileValueProviderFactory)
                factories.RemoveAt(i);
    }

    public void OnResourceExecuted(ResourceExecutedContext context) { }
}
