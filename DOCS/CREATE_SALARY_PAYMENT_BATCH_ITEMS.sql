CREATE TABLE TableSalaryPaymentBatchItem (
    SalaryPaymentBatchId INT NOT NULL,
    SalaryRecordId INT NOT NULL,
    NetSalary DECIMAL(18,2) NOT NULL,
    Status VARCHAR(30) NOT NULL,
    TransactionReference VARCHAR(150) NULL,
    PRIMARY KEY (SalaryPaymentBatchId, SalaryRecordId),
    INDEX IX_SalaryPaymentBatchItem_SalaryRecordId (SalaryRecordId),
    FOREIGN KEY (SalaryPaymentBatchId) REFERENCES TableSalaryPaymentBatch (SalaryPaymentBatchId) ON DELETE CASCADE,
    FOREIGN KEY (SalaryRecordId) REFERENCES TableSalaryRecord (Id) ON DELETE RESTRICT
);
