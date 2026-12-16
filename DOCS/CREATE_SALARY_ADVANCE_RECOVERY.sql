CREATE TABLE TableSalaryAdvanceRecovery (
    SalaryAdvanceId INT NOT NULL,
    Source VARCHAR(20) NOT NULL,
    SourceId INT NOT NULL,
    Amount DECIMAL(18,2) NOT NULL,
    PostedOn DATETIME NOT NULL,
    PRIMARY KEY (SalaryAdvanceId, Source, SourceId),
    INDEX IX_SalaryAdvanceRecovery_Source (Source, SourceId),
    FOREIGN KEY (SalaryAdvanceId) REFERENCES TableSalaryAdvance (SalaryAdvanceId) ON DELETE RESTRICT
);
