using SCP.StorageFSC.Data.Models;

namespace scp.filestorage.Data.Repositories
{
    public interface IUserRepository
    {
        Task<bool> InsertAsync(User user, CancellationToken cancellationToken = default);
        Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        Task<User?> GetByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default);
        Task<User?> GetByNormalizedEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default);
        Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default);
        Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default);
        Task<bool> RecordPasswordFailureAsync(Guid id, string securityStamp, int maxFailedAttempts, DateTime lockedUntilUtc, CancellationToken cancellationToken = default);
        Task<bool> RecordAuthenticationSuccessAsync(Guid id, string securityStamp, bool completeLogin, bool twoFactorUsed, string? ipAddress, CancellationToken cancellationToken = default);
        Task<bool> TryChangePasswordAsync(Guid id, string securityStamp, string passwordHash, string newSecurityStamp, CancellationToken cancellationToken = default);
        Task<bool> TrySetLockStateAsync(Guid id, string securityStamp, bool locked, DateTime? lockedUntilUtc, string newSecurityStamp, CancellationToken cancellationToken = default);
        Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    }
}
