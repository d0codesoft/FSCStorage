// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Identity;
using SCP.StorageFSC.Data.Models;

namespace scp.filestorage.Services.Auth
{
    /// <summary>
    /// Adapts the ASP.NET Core Identity password hasher to storage user accounts.
    /// </summary>
    public sealed class PasswordHashService : IPasswordHashService
    {
        /// <summary>
        /// Framework hasher that encodes and verifies persisted password hashes.
        /// </summary>
        private readonly PasswordHasher<User> _passwordHasher = new();

        /// <inheritdoc />
        public string HashPassword(User user, string password)
        {
            ArgumentNullException.ThrowIfNull(user);

            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("Password cannot be empty.", nameof(password));

            return _passwordHasher.HashPassword(user, password);
        }

        /// <inheritdoc />
        public bool VerifyPassword(User user, string password)
        {
            ArgumentNullException.ThrowIfNull(user);

            if (string.IsNullOrEmpty(user.PasswordHash))
                return false;

            if (string.IsNullOrEmpty(password))
                return false;

            var result = _passwordHasher.VerifyHashedPassword(
                user,
                user.PasswordHash,
                password);

            return result is PasswordVerificationResult.Success
                or PasswordVerificationResult.SuccessRehashNeeded;
        }
    }
}
