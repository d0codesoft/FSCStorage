// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Common
{
    /// <summary>Disposes several owned scopes through one lifetime handle.</summary>
    public sealed class CompositeDisposable : IDisposable
    {
        /// <summary>Owned scopes released together when this handle is disposed.</summary>
        private readonly IDisposable[] _items;

        /// <summary>Initializes a new instance of the CompositeDisposable class.</summary>
        /// <param name="items">Disposable scopes to release together.</param>
        public CompositeDisposable(params IDisposable[] items)
        {
            _items = items;
        }

        /// <summary>Releases the collection of owned disposable scopes.</summary>
        public void Dispose()
        {
            for (var i = _items.Length - 1; i >= 0; i--)
            {
                _items[i].Dispose();
            }
        }
    }

    /// <summary>Provides a no-operation lifetime handle for an absent optional scope.</summary>
    public sealed class EmptyDisposable : IDisposable
    {
        /// <summary>Shared lifetime handle used when an operation has no scope to release.</summary>
        public static readonly EmptyDisposable Instance = new();

        /// <summary>Initializes a new instance of the EmptyDisposable class.</summary>
        private EmptyDisposable()
        {
        }

        /// <summary>Completes without releasing resources because this handle owns none.</summary>
        public void Dispose()
        {
        }
    }
}
