CREATE TABLE IF NOT EXISTS PasswordResetOtps (
    Id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    UserId INT NOT NULL,
    OtpHash VARCHAR(100) NOT NULL,
    ExpiresAt DATETIME(6) NOT NULL,
    Attempts INT NOT NULL DEFAULT 0,
    IsUsed TINYINT(1) NOT NULL DEFAULT 0,
    VerifiedAt DATETIME(6) NULL,
    ResetTokenHash VARCHAR(100) NULL,
    ResetTokenExpiresAt DATETIME(6) NULL,
    CreatedAt DATETIME(6) NOT NULL,
    INDEX IX_PasswordResetOtps_UserId_CreatedAt (UserId, CreatedAt),
    CONSTRAINT FK_PasswordResetOtps_Users_UserId
        FOREIGN KEY (UserId) REFERENCES Users(Id) ON DELETE CASCADE
);
