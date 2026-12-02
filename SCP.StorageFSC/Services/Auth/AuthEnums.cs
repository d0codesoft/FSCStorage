// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Services.Auth
{
    /// <summary>
    /// Defines the result status of a password login operation.
    /// </summary>
    public enum AuthLoginStatus
    {
        /// <summary>The credentials satisfy the authentication requirements and login can complete.</summary>
        Success = 0,
        /// <summary>The supplied credentials did not verify.</summary>
        InvalidCredentials = 1,
        /// <summary>No user matches the login identifier.</summary>
        UserNotFound = 2,
        /// <summary>The identified account is disabled.</summary>
        UserInactive = 3,
        /// <summary>The identified account is currently locked.</summary>
        UserLocked = 4,
        /// <summary>The account password has passed its validity period.</summary>
        PasswordExpired = 5,
        /// <summary>The account must change its password before completing login.</summary>
        PasswordChangeRequired = 6,
        /// <summary>The user must complete a second-factor challenge.</summary>
        TwoFactorRequired = 7
    }

    /// <summary>
    /// Defines the result status of a two-factor verification operation.
    /// </summary>
    public enum TwoFactorVerifyStatus
    {
        /// <summary>The second-factor challenge has been verified.</summary>
        Success = 0,
        /// <summary>The supplied challenge does not identify a usable verification request.</summary>
        InvalidChallenge = 1,
        /// <summary>The challenge is past its verification deadline.</summary>
        ChallengeExpired = 2,
        /// <summary>The challenge can no longer accept verification attempts.</summary>
        ChallengeBlocked = 3,
        /// <summary>The supplied verification code did not match.</summary>
        InvalidCode = 4,
        /// <summary>The requested second-factor method cannot be used.</summary>
        MethodUnavailable = 5,
        /// <summary>The account associated with the challenge is disabled.</summary>
        UserInactive = 6,
        /// <summary>The account associated with the challenge is locked.</summary>
        UserLocked = 7
    }

    /// <summary>
    /// Defines the result status of a two-factor setup operation.
    /// </summary>
    public enum TwoFactorSetupStatus
    {
        /// <summary>The requested second-factor setup step succeeded.</summary>
        Success = 0,
        /// <summary>The user selected for enrollment does not exist.</summary>
        UserNotFound = 1,
        /// <summary>The user selected for enrollment is disabled.</summary>
        UserInactive = 2,
        /// <summary>A method of the requested type already exists for the user.</summary>
        MethodAlreadyExists = 3,
        /// <summary>The confirmation code did not verify against the enrollment secret.</summary>
        InvalidCode = 4,
        /// <summary>The account security state changed while enrollment was in progress.</summary>
        SecurityStateChanged = 5
    }
}
