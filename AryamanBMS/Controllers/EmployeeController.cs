using AryamanBMS.Data;
using AryamanBMS.Models;
using AryamanBMS.Repositories.Interfaces;
using AryamanBMS.Services.Interface;
using AryamanBMS.Services.Interfaces;
using AryamanBMS.ViewModels;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Controllers
{
    [Authorize]
    public class EmployeeController : Controller
    {
        #region Actions

        private readonly IEmployeeRepository _employeeRepository;
        private readonly IDepartmentRepository _departmentRepository;
        private readonly IDesignationRepository _designationRepository;
        private readonly UserManager<ApplicationUserModel> _userManager;

        private readonly ApplicationDbContext _context;
        private readonly IEmployeeAcademicRepository _employeeAcademicRepository;
        private readonly IEmployeeDocumentRepository _employeeDocumentRepository;
        private readonly IEmployeeDocumentService _employeeDocumentService;
        private readonly INotificationService _notificationService;
        private readonly ILocationRepository _locationRepository;

        private readonly IEmployeePreviousEmploymentRepository _employeePreviousEmploymentRepository;

        public EmployeeController(
            IEmployeeRepository employeeRepository,
            IDepartmentRepository departmentRepository,
            IDesignationRepository designationRepository,
            UserManager<ApplicationUserModel> userManager,
            ApplicationDbContext context,
            IEmployeeAcademicRepository employeeAcademicRepository,
            IEmployeeDocumentRepository employeeDocumentRepository,
            IEmployeeDocumentService employeeDocumentService,
            INotificationService notificationService,
            ILocationRepository locationRepository,
            IEmployeePreviousEmploymentRepository employeePreviousEmploymentRepository
        )
        {
            _employeeRepository = employeeRepository;
            _departmentRepository = departmentRepository;
            _designationRepository = designationRepository;
            _userManager = userManager;
            _context = context;
            _employeeAcademicRepository = employeeAcademicRepository;
            _employeeDocumentRepository = employeeDocumentRepository;
            _employeeDocumentService = employeeDocumentService;
            _notificationService = notificationService;
            _locationRepository = locationRepository;
            _employeePreviousEmploymentRepository = employeePreviousEmploymentRepository;
        }

        [Authorize(Roles = "Admin,HR,Master")]
        public async Task<IActionResult> Index(
            string? searchText,
            string statusFilter = "All",
            int? departmentId = null,
            int? designationId = null,
            string? employmentType = null,
            string userFilter = "All",
            DateTime? joiningFrom = null,
            DateTime? joiningTo = null,
            string sortBy = "EmployeeCode",
            string sortOrder = "asc",
            int page = 1,
            int pageSize = 10,
            string? dashboardFilter = null
        )
        {
            pageSize = pageSize <= 0 ? 10 : pageSize;

            var allEmployees = await _employeeRepository.GetAllAsync();

            var employees = allEmployees.AsQueryable();

            ViewBag.TotalEmployees = allEmployees.Count();
            ViewBag.ActiveEmployees = allEmployees.Count(e => e.IsActive);
            ViewBag.InactiveEmployees = allEmployees.Count(e => !e.IsActive);

            // Populate filter dropdowns
            ViewBag.Departments = await _departmentRepository
                .Departments.OrderBy(d => d.DepartmentName)
                .ToListAsync();

            ViewBag.Designations = await _designationRepository
                .Designations.OrderBy(d => d.DesignationName)
                .ToListAsync();

            // Search filter
            if (!string.IsNullOrWhiteSpace(searchText))
            {
                searchText = searchText.Trim();

                employees = employees.Where(e =>
                    (
                        !string.IsNullOrEmpty(e.EmployeeCode)
                        && e.EmployeeCode.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                    )
                    || (
                        !string.IsNullOrEmpty(e.FirstName)
                        && e.FirstName.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                    )
                    || (
                        !string.IsNullOrEmpty(e.MiddleName)
                        && e.MiddleName.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                    )
                    || (
                        !string.IsNullOrEmpty(e.LastName)
                        && e.LastName.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                    )
                    || (
                        !string.IsNullOrEmpty(e.OfficialEmail)
                        && e.OfficialEmail.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                    )
                    || (
                        !string.IsNullOrEmpty(e.PersonalEmail)
                        && e.PersonalEmail.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                    )
                    || (
                        !string.IsNullOrEmpty(e.MobileNumber)
                        && e.MobileNumber.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                    )
                );
            }

            if (!string.IsNullOrWhiteSpace(dashboardFilter))
            {
                DateTime today = DateTime.Today;
                DateTime monthStart = new(today.Year, today.Month, 1);
                DateTime nextMonth = monthStart.AddMonths(1);
                int fyStartYear = today.Month >= 4 ? today.Year : today.Year - 1;
                DateTime fyStart = new(fyStartYear, 4, 1);
                DateTime fyEnd = fyStart.AddYears(1);

                switch (dashboardFilter.Trim().ToLowerInvariant())
                {
                    case "upcoming-exits":
                        DateTime exitWindowEnd = today.AddDays(30);
                        employees = employees.Where(e =>
                            e.LastWorkingDate.HasValue
                            && e.LastWorkingDate.Value.Date >= today
                            && e.LastWorkingDate.Value.Date <= exitWindowEnd
                        );
                        break;

                    case "joined-this-month":
                        employees = employees.Where(e =>
                            e.JoiningDate >= monthStart && e.JoiningDate < nextMonth
                        );
                        break;

                    case "joined-this-fy":
                        employees = employees.Where(e =>
                            e.JoiningDate >= fyStart && e.JoiningDate < fyEnd
                        );
                        break;

                    case "missing-compliance":
                        employees = employees.Where(e =>
                            string.IsNullOrWhiteSpace(e.PanNo)
                            || string.IsNullOrWhiteSpace(e.AadhaarNo)
                            || string.IsNullOrWhiteSpace(e.UanNo)
                            || string.IsNullOrWhiteSpace(e.EsicNo)
                            || string.IsNullOrWhiteSpace(e.OfficialEmail)
                            || string.IsNullOrWhiteSpace(e.MobileNumber)
                        );
                        break;

                    case "missing-pan":
                        employees = employees.Where(e => string.IsNullOrWhiteSpace(e.PanNo));
                        break;

                    case "missing-aadhaar":
                        employees = employees.Where(e => string.IsNullOrWhiteSpace(e.AadhaarNo));
                        break;

                    case "missing-uan":
                        employees = employees.Where(e => string.IsNullOrWhiteSpace(e.UanNo));
                        break;

                    case "missing-esic":
                        employees = employees.Where(e => string.IsNullOrWhiteSpace(e.EsicNo));
                        break;

                    case "missing-official-email":
                        employees = employees.Where(e =>
                            string.IsNullOrWhiteSpace(e.OfficialEmail)
                        );
                        break;

                    case "missing-mobile":
                        employees = employees.Where(e => string.IsNullOrWhiteSpace(e.MobileNumber));
                        break;

                    case "no-documents":
                        var empIdsWithAnyDoc = await _context
                            .EmployeeDocuments.Select(d => d.EmployeeId)
                            .Distinct()
                            .ToListAsync();
                        employees = employees.Where(e => !empIdsWithAnyDoc.Contains(e.Id));
                        break;

                    case "missing-pan-doc":
                    case "missing-aadhaar-doc":
                    case "missing-bank-proof":
                    case "missing-address-proof":
                    case "missing-offer-letter":
                    case "missing-signed-nda":
                        string docType = dashboardFilter.Trim().ToLowerInvariant() switch
                        {
                            "missing-pan-doc" => "PAN Card",
                            "missing-aadhaar-doc" => "Aadhaar Card",
                            "missing-bank-proof" => "Bank Proof",
                            "missing-address-proof" => "Address Proof",
                            "missing-offer-letter" => "Offer Letter",
                            _ => "Signed NDA",
                        };
                        var empIdsWithDoc = await _context
                            .EmployeeDocuments.Where(d => d.DocumentType == docType)
                            .Select(d => d.EmployeeId)
                            .Distinct()
                            .ToListAsync();
                        employees = employees.Where(e => !empIdsWithDoc.Contains(e.Id));
                        break;
                }
            }

            if (statusFilter == "Active")
            {
                employees = employees.Where(e => e.IsActive);
            }
            else if (statusFilter == "Inactive")
            {
                employees = employees.Where(e => !e.IsActive);
            }

            // Department filter
            if (departmentId.HasValue && departmentId.Value > 0)
            {
                employees = employees.Where(e => e.DepartmentId == departmentId.Value);
            }

            // Designation filter
            if (designationId.HasValue && designationId.Value > 0)
            {
                employees = employees.Where(e => e.DesignationId == designationId.Value);
            }

            // Employment Type filter
            if (!string.IsNullOrWhiteSpace(employmentType) && employmentType != "All")
            {
                employees = employees.Where(e =>
                    string.Equals(
                        e.EmploymentType,
                        employmentType,
                        StringComparison.OrdinalIgnoreCase
                    )
                );
            }

            // User Account mapping filter
            if (userFilter == "Mapped")
            {
                employees = employees.Where(e => !string.IsNullOrEmpty(e.ApplicationUserId));
            }
            else if (userFilter == "Unmapped")
            {
                employees = employees.Where(e => string.IsNullOrEmpty(e.ApplicationUserId));
            }

            // Joining Date range filter
            if (joiningFrom.HasValue)
            {
                employees = employees.Where(e => e.JoiningDate >= joiningFrom.Value.Date);
            }

            if (joiningTo.HasValue)
            {
                employees = employees.Where(e =>
                    e.JoiningDate <= joiningTo.Value.Date.AddDays(1).AddTicks(-1)
                );
            }

            // Sorting
            bool descending = string.Equals(sortOrder, "desc", StringComparison.OrdinalIgnoreCase);

            employees = sortBy switch
            {
                "Name" => descending
                    ? employees
                        .OrderByDescending(e => e.FirstName)
                        .ThenByDescending(e => e.LastName)
                    : employees.OrderBy(e => e.FirstName).ThenBy(e => e.LastName),

                "Department" => descending
                    ? employees.OrderByDescending(e =>
                        e.Department != null ? e.Department.DepartmentName : null
                    )
                    : employees.OrderBy(e =>
                        e.Department != null ? e.Department.DepartmentName : null
                    ),

                "Designation" => descending
                    ? employees.OrderByDescending(e =>
                        e.Designation != null ? e.Designation.DesignationName : null
                    )
                    : employees.OrderBy(e =>
                        e.Designation != null ? e.Designation.DesignationName : null
                    ),

                "JoiningDate" => descending
                    ? employees.OrderByDescending(e => e.JoiningDate)
                    : employees.OrderBy(e => e.JoiningDate),

                "Status" => descending
                    ? employees.OrderByDescending(e => e.IsActive)
                    : employees.OrderBy(e => e.IsActive),

                _ => descending
                    ? employees.OrderByDescending(e => e.EmployeeCode)
                    : employees.OrderBy(e => e.EmployeeCode),
            };

            int totalRecords = employees.Count();

            int totalPages = (int)Math.Ceiling(totalRecords / (double)pageSize);

            page = page < 1 ? 1 : page;

            if (totalPages > 0 && page > totalPages)
            {
                page = totalPages;
            }

            var employeePage = employees.Skip((page - 1) * pageSize).Take(pageSize).ToList();

            var routeValues = new Dictionary<string, string>();

            if (!string.IsNullOrWhiteSpace(searchText))
            {
                routeValues["searchText"] = searchText;
            }

            if (!string.IsNullOrWhiteSpace(statusFilter) && statusFilter != "All")
            {
                routeValues["statusFilter"] = statusFilter;
            }

            if (departmentId.HasValue && departmentId.Value > 0)
            {
                routeValues["departmentId"] = departmentId.Value.ToString();
            }

            if (designationId.HasValue && designationId.Value > 0)
            {
                routeValues["designationId"] = designationId.Value.ToString();
            }

            if (!string.IsNullOrWhiteSpace(employmentType) && employmentType != "All")
            {
                routeValues["employmentType"] = employmentType;
            }

            if (!string.IsNullOrWhiteSpace(userFilter) && userFilter != "All")
            {
                routeValues["userFilter"] = userFilter;
            }

            if (joiningFrom.HasValue)
            {
                routeValues["joiningFrom"] = joiningFrom.Value.ToString("yyyy-MM-dd");
            }

            if (joiningTo.HasValue)
            {
                routeValues["joiningTo"] = joiningTo.Value.ToString("yyyy-MM-dd");
            }

            routeValues["sortBy"] = sortBy;
            routeValues["sortOrder"] = sortOrder;
            routeValues["pageSize"] = pageSize.ToString();

            var model = new PagedListViewModel<EmployeeModel>
            {
                Items = employeePage,

                Pagination = new PaginationViewModel
                {
                    CurrentPage = page,
                    PageSize = pageSize,
                    TotalRecords = totalRecords,
                    ControllerName = "Employee",
                    ActionName = nameof(Index),
                    RouteValues = routeValues,
                },
            };

            ViewBag.SearchText = searchText;
            ViewBag.StatusFilter = statusFilter;
            ViewBag.DepartmentId = departmentId;
            ViewBag.DesignationId = designationId;
            ViewBag.EmploymentType = employmentType;
            ViewBag.UserFilter = userFilter;
            ViewBag.JoiningFrom = joiningFrom;
            ViewBag.JoiningTo = joiningTo;
            ViewBag.SortBy = sortBy;
            ViewBag.SortOrder = sortOrder;
            ViewBag.PageSize = pageSize;
            ViewBag.TotalRecords = totalRecords;

            return View(model);
        }

        [Authorize(Roles = "Admin,HR")]
        [HttpGet]
        public async Task<IActionResult> Create()
        {
            await LoadDropdownsAsync();

            var model = new EmployeeFormViewModel
            {
                Employee = new EmployeeModel { JoiningDate = DateTime.Today, IsActive = true },

                Academics = new List<EmployeeAcademicInputViewModel> { new() },

                StatutoryDocuments = GetStatutoryDocumentInputs(),

                JoiningDocuments = GetJoiningDocumentInputs(),

                OtherJoiningDocuments = new List<EmployeeDocumentInputViewModel> { new() },

                PreviousEmployments = new List<EmployeePreviousEmploymentInputViewModel> { new() },
            };

            return View(model);
        }

        [Authorize(Roles = "Admin,HR")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(EmployeeFormViewModel model)
        {
            model.Academics ??= new List<EmployeeAcademicInputViewModel>();
            model.PreviousEmployments ??= new List<EmployeePreviousEmploymentInputViewModel>();
            RemoveBlankOtherJoiningDocuments(model);

            for (int i = model.PreviousEmployments.Count - 1; i >= 0; i--)
            {
                if (IsBlankPreviousEmploymentRow(model.PreviousEmployments[i]))
                {
                    ModelState.Remove($"PreviousEmployments[{i}].CompanyName");
                    ModelState.Remove($"PreviousEmployments[{i}].StartDate");
                    ModelState.Remove($"PreviousEmployments[{i}].EndDate");
                    model.PreviousEmployments.RemoveAt(i);
                }
            }

            for (int i = model.Academics.Count - 1; i >= 0; i--)
            {
                if (IsBlankAcademicRow(model.Academics[i]))
                {
                    ModelState.Remove($"Academics[{i}].QualificationLevel");
                    ModelState.Remove($"Academics[{i}].Documents");
                    model.Academics.RemoveAt(i);
                }
            }

            model.Academics = model.Academics.Where(x => !IsBlankAcademicRow(x)).ToList();

            model.PreviousEmployments = model
                .PreviousEmployments.Where(x => !IsBlankPreviousEmploymentRow(x))
                .ToList();

            var employee = model.Employee;

            bool codeExists = await _employeeRepository.Employees.AnyAsync(x =>
                x.EmployeeCode == employee.EmployeeCode
            );

            if (codeExists)
            {
                ModelState.AddModelError("Employee.EmployeeCode", "Employee Code already exists.");
            }

            if (employee.DateOfBirth > DateTime.Today)
            {
                ModelState.AddModelError(
                    "Employee.DateOfBirth",
                    "Date of Birth cannot be in future."
                );
            }

            if (employee.JoiningDate > DateTime.Today)
            {
                ModelState.AddModelError(
                    "Employee.JoiningDate",
                    "Joining Date cannot be in future."
                );
            }

            if (model.Academics.Count(x => x.IsHighestQualification) > 1)
            {
                ModelState.AddModelError("Academics", "Only one highest qualification is allowed.");
            }

            ValidateFixedPdfDocuments(model.StatutoryDocuments, "StatutoryDocuments");

            ValidateFixedPdfDocuments(model.JoiningDocuments, "JoiningDocuments");
            ValidateOtherJoiningDocuments(model.OtherJoiningDocuments);
            ValidateFixedPdfDocuments(
                BuildOtherJoiningDocumentInputs(model.OtherJoiningDocuments),
                "OtherJoiningDocuments"
            );

            for (int i = 0; i < model.Academics.Count; i++)
            {
                var academic = model.Academics[i];

                if (string.IsNullOrWhiteSpace(academic.QualificationLevel))
                {
                    ModelState.AddModelError(
                        $"Academics[{i}].QualificationLevel",
                        "Qualification level is required when academic details are entered."
                    );
                }

                ValidateAcademicDocuments(academic.Documents, $"Academics[{i}].Documents");
            }

            model.PreviousEmployments ??= new List<EmployeePreviousEmploymentInputViewModel>();

            ValidatePreviousEmployments(model.PreviousEmployments);

            if (!ModelState.IsValid)
            {
                model.StatutoryDocuments = RestoreDocumentInputs(
                    model.StatutoryDocuments,
                    GetStatutoryDocumentInputs()
                );

                model.JoiningDocuments = RestoreDocumentInputs(
                    model.JoiningDocuments,
                    GetJoiningDocumentInputs()
                );

                await LoadDropdownsAsync();

                return View(model);
            }

            employee.EsicNo = string.IsNullOrWhiteSpace(employee.EsicNo)
                ? null
                : employee.EsicNo.Trim();

            var storedFiles = new List<string>();

            await using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                await _employeeRepository.AddAsync(employee);
                await _employeeRepository.SaveAsync();

                var previousEmploymentPairs =
                    new List<(
                        EmployeePreviousEmploymentInputViewModel Input,
                        EmployeePreviousEmploymentModel Entity
                    )>();

                foreach (var input in model.PreviousEmployments)
                {
                    bool rowIsEmpty =
                        string.IsNullOrWhiteSpace(input.CompanyName)
                        && !input.StartDate.HasValue
                        && !input.EndDate.HasValue
                        && (
                            input.ExperienceLetters == null
                            || !input.ExperienceLetters.Any(f => f != null && f.Length > 0)
                        )
                        && (
                            input.RelievingLetters == null
                            || !input.RelievingLetters.Any(f => f != null && f.Length > 0)
                        );

                    if (rowIsEmpty)
                    {
                        continue;
                    }

                    var previousEmployment = new EmployeePreviousEmploymentModel
                    {
                        EmployeeId = employee.Id,
                        CompanyName = input.CompanyName!.Trim(),
                        Designation = input.Designation,
                        Department = input.Department,
                        EmploymentType = input.EmploymentType,
                        StartDate = input.StartDate!.Value,
                        EndDate = input.EndDate!.Value,
                        LastSalary = input.LastSalary,
                        ReasonForLeaving = input.ReasonForLeaving,
                        CompanyAddress = input.CompanyAddress,
                        CompanyCity = input.CompanyCity,
                        CompanyState = input.CompanyState,
                        CompanyPinCode = input.CompanyPinCode,
                        CompanyWebsite = input.CompanyWebsite,
                        HRContactName = input.HRContactName,
                        HRContactEmail = input.HRContactEmail,
                        HRContactNumber = input.HRContactNumber,
                        CreatedOn = DateTime.Now,
                    };

                    await _employeePreviousEmploymentRepository.AddAsync(previousEmployment);

                    previousEmploymentPairs.Add((input, previousEmployment));
                }

                await _employeePreviousEmploymentRepository.SaveAsync();

                int previousEmploymentDocumentCount = 0;

                foreach (var pair in previousEmploymentPairs)
                {
                    previousEmploymentDocumentCount += await SavePreviousEmploymentDocumentsAsync(
                        pair.Input.ExperienceLetters,
                        employee,
                        pair.Entity.Id,
                        "Experience Letter",
                        storedFiles
                    );

                    previousEmploymentDocumentCount += await SavePreviousEmploymentDocumentsAsync(
                        pair.Input.RelievingLetters,
                        employee,
                        pair.Entity.Id,
                        "Relieving Letter",
                        storedFiles
                    );
                }

                var academicPairs =
                    new List<(
                        EmployeeAcademicInputViewModel Input,
                        EmployeeAcademicModel Entity
                    )>();

                foreach (var input in model.Academics)
                {
                    if (IsBlankAcademicRow(input))
                    {
                        continue;
                    }

                    var academic = new EmployeeAcademicModel
                    {
                        EmployeeId = employee.Id,
                        QualificationLevel = input.QualificationLevel ?? string.Empty,
                        CourseName = input.CourseName,
                        Specialization = input.Specialization,
                        InstituteName = input.InstituteName,
                        BoardOrUniversity = input.BoardOrUniversity,
                        PassingYear = input.PassingYear,
                        ResultType = input.ResultType,
                        Score = input.Score,
                        Grade = input.Grade,
                        IsHighestQualification = input.IsHighestQualification,
                    };

                    await _employeeAcademicRepository.AddAsync(academic);

                    academicPairs.Add((input, academic));
                }

                await _employeeAcademicRepository.SaveAsync();

                foreach (var pair in academicPairs)
                {
                    foreach (var file in pair.Input.Documents ?? new List<IFormFile>())
                    {
                        if (file == null || file.Length == 0)
                        {
                            continue;
                        }

                        var document = await _employeeDocumentService.SaveAsync(
                            file,
                            employee.EmployeeCode ?? $"EMP{employee.Id}",
                            pair.Input.DocumentType,
                            User.Identity?.Name
                        );

                        document.EmployeeId = employee.Id;
                        document.EmployeeAcademicId = pair.Entity.Id;
                        document.DocumentCategory = "Academic";

                        storedFiles.Add(document.StoragePath);

                        await _employeeDocumentRepository.AddAsync(document);
                    }
                }

                int statutoryUploadCount = await SaveFixedDocumentsAsync(
                    model.StatutoryDocuments,
                    employee,
                    "Statutory",
                    storedFiles
                );

                int joiningUploadCount = await SaveFixedDocumentsAsync(
                    model.JoiningDocuments,
                    employee,
                    "Joining",
                    storedFiles
                );

                joiningUploadCount += await SaveFixedDocumentsAsync(
                    BuildOtherJoiningDocumentInputs(model.OtherJoiningDocuments),
                    employee,
                    "Joining",
                    storedFiles
                );

                await _employeeDocumentRepository.SaveAsync();
                await transaction.CommitAsync();

                int totalUploadedDocuments =
                    academicPairs.Sum(x =>
                        x.Input.Documents?.Count(f => f != null && f.Length > 0) ?? 0
                    )
                    + statutoryUploadCount
                    + joiningUploadCount
                    + previousEmploymentDocumentCount;

                TempData["Success"] =
                    totalUploadedDocuments > 0
                        ? $"Employee created successfully. {totalUploadedDocuments} document(s) uploaded successfully."
                        : "Employee created successfully.";

                await NotifyEmployeeUserAsync(
                    employee.Id,
                    "Employee Profile Created",
                    "Your employee profile has been created.",
                    "EmployeeProfileCreated",
                    "/Employee/Profile"
                );

                return RedirectToAction(nameof(Details), new { id = employee.Id });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();

                foreach (var path in storedFiles)
                {
                    await _employeeDocumentService.DeleteAsync(path);
                }

                ModelState.AddModelError("", $"Employee could not be created: {ex.Message}");

                await LoadDropdownsAsync();

                return View(model);
            }
        }

        [Authorize(Roles = "Admin,HR")]
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            var employee = await _employeeRepository.GetByIdAsync(id);

            if (employee == null)
            {
                return NotFound();
            }

            var academics = await _employeeAcademicRepository
                .Academics.AsNoTracking()
                .Include(x => x.Documents)
                .Where(x => x.EmployeeId == id)
                .OrderBy(x => x.PassingYear)
                .Select(x => new EmployeeAcademicInputViewModel
                {
                    Id = x.Id,
                    QualificationLevel = x.QualificationLevel,
                    CourseName = x.CourseName,
                    Specialization = x.Specialization,
                    InstituteName = x.InstituteName,
                    BoardOrUniversity = x.BoardOrUniversity,
                    PassingYear = x.PassingYear,
                    ResultType = x.ResultType,
                    Score = x.Score,
                    Grade = x.Grade,
                    IsHighestQualification = x.IsHighestQualification,
                    ExistingDocuments = x.Documents.ToList(),
                })
                .ToListAsync();

            if (!academics.Any())
            {
                academics.Add(new EmployeeAcademicInputViewModel());
            }

            var fixedDocuments = await _context
                .EmployeeDocuments.AsNoTracking()
                .Where(x => x.EmployeeId == id && x.EmployeeAcademicId == null)
                .ToListAsync();

            var previousEmployments = await _employeePreviousEmploymentRepository
                .PreviousEmployments.AsNoTracking()
                .Include(x => x.Documents)
                .Where(x => x.EmployeeId == id)
                .OrderByDescending(x => x.EndDate)
                .Select(x => new EmployeePreviousEmploymentInputViewModel
                {
                    Id = x.Id,
                    CompanyName = x.CompanyName,
                    Designation = x.Designation,
                    Department = x.Department,
                    EmploymentType = x.EmploymentType,
                    StartDate = x.StartDate,
                    EndDate = x.EndDate,
                    LastSalary = x.LastSalary,
                    ReasonForLeaving = x.ReasonForLeaving,
                    CompanyAddress = x.CompanyAddress,
                    CompanyCity = x.CompanyCity,
                    CompanyState = x.CompanyState,
                    CompanyPinCode = x.CompanyPinCode,
                    CompanyWebsite = x.CompanyWebsite,
                    HRContactName = x.HRContactName,
                    HRContactEmail = x.HRContactEmail,
                    HRContactNumber = x.HRContactNumber,

                    ExistingExperienceLetters = x
                        .Documents.Where(d => d.DocumentType == "Experience Letter")
                        .ToList(),

                    ExistingRelievingLetters = x
                        .Documents.Where(d => d.DocumentType == "Relieving Letter")
                        .ToList(),
                })
                .ToListAsync();

            var model = new EmployeeFormViewModel
            {
                Employee = employee,

                Academics = academics,

                StatutoryDocuments = BuildFixedDocumentInputs(
                    GetStatutoryDocumentInputs(),
                    fixedDocuments.Where(x => x.DocumentCategory == "Statutory")
                ),

                JoiningDocuments = BuildFixedDocumentInputs(
                    GetJoiningDocumentInputs(),
                    fixedDocuments.Where(x => x.DocumentCategory == "Joining")
                ),

                OtherJoiningDocuments = BuildOtherJoiningDocumentInputs(
                    fixedDocuments.Where(x =>
                        x.DocumentCategory == "Joining"
                        && x.DocumentType.StartsWith("Other Joining Document - ")
                    )
                ),

                PreviousEmployments = previousEmployments,
            };

            await LoadDropdownsAsync();

            if (!model.OtherJoiningDocuments.Any())
            {
                model.OtherJoiningDocuments.Add(new EmployeeDocumentInputViewModel());
            }

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Edit(EmployeeFormViewModel model)
        {
            var inputEmployee = model.Employee;

            model.PreviousEmployments ??= new List<EmployeePreviousEmploymentInputViewModel>();

            model.RemovedPreviousEmploymentIds ??= new List<int>();

            var removedPreviousEmploymentIds = model.RemovedPreviousEmploymentIds.ToHashSet();

            model.PreviousEmployments = model
                .PreviousEmployments.Where(x =>
                    !x.Id.HasValue || !removedPreviousEmploymentIds.Contains(x.Id.Value)
                )
                .ToList();

            model.Academics ??= new List<EmployeeAcademicInputViewModel>();

            for (int i = 0; i < model.Academics.Count; i++)
            {
                var academic = model.Academics[i];

                if (IsBlankAcademicRow(academic))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(academic.QualificationLevel))
                {
                    ModelState.AddModelError(
                        $"Academics[{i}].QualificationLevel",
                        "Qualification level is required when academic details are entered."
                    );
                }

                ValidateAcademicDocuments(academic.Documents, $"Academics[{i}].Documents");
            }

            model.RemovedAcademicIds ??= new List<int>();

            var removedAcademicIds = model.RemovedAcademicIds.ToHashSet();

            model.Academics = model
                .Academics.Where(x => !x.Id.HasValue || !removedAcademicIds.Contains(x.Id.Value))
                .ToList();

            model.Academics = model
                .Academics.Select((academic, index) => new { Academic = academic, Index = index })
                .GroupBy(x =>
                    x.Academic.Id.HasValue ? $"Existing-{x.Academic.Id.Value}" : $"New-{x.Index}"
                )
                .Select(x => x.First().Academic)
                .ToList();

            for (int i = model.PreviousEmployments.Count - 1; i >= 0; i--)
            {
                if (
                    !model.PreviousEmployments[i].Id.HasValue
                    && IsBlankPreviousEmploymentRow(model.PreviousEmployments[i])
                )
                {
                    ModelState.Remove($"PreviousEmployments[{i}].CompanyName");
                    ModelState.Remove($"PreviousEmployments[{i}].StartDate");
                    ModelState.Remove($"PreviousEmployments[{i}].EndDate");

                    model.PreviousEmployments.RemoveAt(i);
                }
            }

            for (int i = model.Academics.Count - 1; i >= 0; i--)
            {
                if (!model.Academics[i].Id.HasValue && IsBlankAcademicRow(model.Academics[i]))
                {
                    ModelState.Remove($"Academics[{i}].QualificationLevel");
                    ModelState.Remove($"Academics[{i}].Documents");

                    model.Academics.RemoveAt(i);
                }
            }

            model.StatutoryDocuments ??= new List<EmployeeDocumentInputViewModel>();

            model.JoiningDocuments ??= new List<EmployeeDocumentInputViewModel>();

            RemoveBlankOtherJoiningDocuments(model);

            for (int i = 0; i < model.Academics.Count; i++)
            {
                ModelState.Remove($"Academics[{i}].ExistingDocuments");
            }

            for (int i = 0; i < model.StatutoryDocuments.Count; i++)
            {
                ModelState.Remove($"StatutoryDocuments[{i}].ExistingDocuments");
            }

            for (int i = 0; i < model.JoiningDocuments.Count; i++)
            {
                ModelState.Remove($"JoiningDocuments[{i}].ExistingDocuments");
            }

            for (int i = 0; i < model.OtherJoiningDocuments.Count; i++)
            {
                ModelState.Remove($"OtherJoiningDocuments[{i}].ExistingDocuments");
            }

            var existingEmployee = await _employeeRepository.GetByIdAsync(inputEmployee.Id);

            if (existingEmployee == null)
            {
                return NotFound();
            }

            bool codeExists = await _employeeRepository.Employees.AnyAsync(x =>
                x.EmployeeCode == inputEmployee.EmployeeCode && x.Id != inputEmployee.Id
            );

            if (codeExists)
            {
                ModelState.AddModelError("Employee.EmployeeCode", "Employee Code already exists.");
            }

            if (inputEmployee.DateOfBirth > DateTime.Today)
            {
                ModelState.AddModelError(
                    "Employee.DateOfBirth",
                    "Date of Birth cannot be in future."
                );
            }

            if (inputEmployee.JoiningDate > DateTime.Today)
            {
                ModelState.AddModelError(
                    "Employee.JoiningDate",
                    "Joining Date cannot be in future."
                );
            }

            if (!string.IsNullOrWhiteSpace(inputEmployee.ApplicationUserId))
            {
                bool userMapped = await _employeeRepository.Employees.AnyAsync(x =>
                    x.ApplicationUserId == inputEmployee.ApplicationUserId
                    && x.Id != inputEmployee.Id
                );

                if (userMapped)
                {
                    ModelState.AddModelError(
                        "Employee.ApplicationUserId",
                        "Selected user is already assigned."
                    );
                }
            }

            model.Academics ??= new List<EmployeeAcademicInputViewModel>();

            int highestQualificationCount = model.Academics.Count(x => x.IsHighestQualification);

            if (highestQualificationCount > 1)
            {
                ModelState.AddModelError(
                    string.Empty,
                    "Only one highest qualification is allowed."
                );
            }
            ValidateFixedPdfDocuments(model.StatutoryDocuments, "StatutoryDocuments");

            ValidateFixedPdfDocuments(model.JoiningDocuments, "JoiningDocuments");
            ValidateOtherJoiningDocuments(model.OtherJoiningDocuments);
            ValidateFixedPdfDocuments(
                BuildOtherJoiningDocumentInputs(model.OtherJoiningDocuments),
                "OtherJoiningDocuments"
            );

            ValidatePreviousEmployments(model.PreviousEmployments);

            if (!ModelState.IsValid)
            {
                model.Academics = model
                    .Academics.Where(x =>
                        !x.Id.HasValue || !removedAcademicIds.Contains(x.Id.Value)
                    )
                    .ToList();

                await ReloadExistingDocumentsAsync(model);
                await LoadExistingFixedDocumentsAsync(model);
                await ReloadExistingPreviousEmploymentDocumentsAsync(model);
                await LoadDropdownsAsync();

                return View(model);
            }

            var newFilePaths = new List<string>();
            var deletedFilePaths = new List<string>();

            await using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                inputEmployee.EsicNo = string.IsNullOrWhiteSpace(inputEmployee.EsicNo)
                    ? null
                    : inputEmployee.EsicNo.Trim();

                _context.Entry(existingEmployee).CurrentValues.SetValues(inputEmployee);

                var existingAcademics = await _employeeAcademicRepository
                    .Academics.Include(x => x.Documents)
                    .Where(x => x.EmployeeId == inputEmployee.Id)
                    .ToListAsync();

                var existingPreviousEmployments = await _employeePreviousEmploymentRepository
                    .PreviousEmployments.Include(x => x.Documents)
                    .Where(x => x.EmployeeId == inputEmployee.Id)
                    .ToListAsync();

                var submittedPreviousEmploymentIds = model
                    .PreviousEmployments.Where(x => x.Id.HasValue)
                    .Select(x => x.Id!.Value)
                    .ToHashSet();

                foreach (
                    var previousEmployment in existingPreviousEmployments.Where(x =>
                        !submittedPreviousEmploymentIds.Contains(x.Id)
                    )
                )
                {
                    foreach (var document in previousEmployment.Documents)
                    {
                        if (!string.IsNullOrWhiteSpace(document.StoragePath))
                        {
                            deletedFilePaths.Add(document.StoragePath);
                        }

                        await _employeeDocumentRepository.DeleteAsync(document);
                    }

                    await _employeePreviousEmploymentRepository.DeleteAsync(previousEmployment);
                }

                var previousEmploymentPairs =
                    new List<(
                        EmployeePreviousEmploymentInputViewModel Input,
                        EmployeePreviousEmploymentModel Entity
                    )>();

                foreach (var input in model.PreviousEmployments)
                {
                    bool rowIsEmpty =
                        string.IsNullOrWhiteSpace(input.CompanyName)
                        && !input.StartDate.HasValue
                        && !input.EndDate.HasValue
                        && (
                            input.ExperienceLetters == null
                            || !input.ExperienceLetters.Any(f => f != null && f.Length > 0)
                        )
                        && (
                            input.RelievingLetters == null
                            || !input.RelievingLetters.Any(f => f != null && f.Length > 0)
                        );

                    if (rowIsEmpty)
                    {
                        continue;
                    }

                    EmployeePreviousEmploymentModel previousEmployment;

                    if (input.Id.HasValue)
                    {
                        previousEmployment = existingPreviousEmployments.FirstOrDefault(x =>
                            x.Id == input.Id.Value
                        )
                            ?? throw new InvalidOperationException(
                                "Previous employment record not found."
                            );

                        previousEmployment.CompanyName = input.CompanyName!.Trim();

                        previousEmployment.Designation = input.Designation;

                        previousEmployment.Department = input.Department;

                        previousEmployment.EmploymentType = input.EmploymentType;

                        previousEmployment.StartDate = input.StartDate!.Value;

                        previousEmployment.EndDate = input.EndDate!.Value;

                        previousEmployment.LastSalary = input.LastSalary;

                        previousEmployment.ReasonForLeaving = input.ReasonForLeaving;

                        previousEmployment.CompanyAddress = input.CompanyAddress;

                        previousEmployment.CompanyCity = input.CompanyCity;

                        previousEmployment.CompanyState = input.CompanyState;

                        previousEmployment.CompanyPinCode = input.CompanyPinCode;

                        previousEmployment.CompanyWebsite = input.CompanyWebsite;

                        previousEmployment.HRContactName = input.HRContactName;

                        previousEmployment.HRContactEmail = input.HRContactEmail;

                        previousEmployment.HRContactNumber = input.HRContactNumber;

                        previousEmployment.UpdatedOn = DateTime.Now;

                        await _employeePreviousEmploymentRepository.UpdateAsync(previousEmployment);
                    }
                    else
                    {
                        previousEmployment = new EmployeePreviousEmploymentModel
                        {
                            EmployeeId = inputEmployee.Id,

                            CompanyName = input.CompanyName!.Trim(),

                            Designation = input.Designation,

                            Department = input.Department,

                            EmploymentType = input.EmploymentType,

                            StartDate = input.StartDate!.Value,

                            EndDate = input.EndDate!.Value,

                            LastSalary = input.LastSalary,

                            ReasonForLeaving = input.ReasonForLeaving,

                            CompanyAddress = input.CompanyAddress,

                            CompanyCity = input.CompanyCity,

                            CompanyState = input.CompanyState,

                            CompanyPinCode = input.CompanyPinCode,

                            CompanyWebsite = input.CompanyWebsite,

                            HRContactName = input.HRContactName,

                            HRContactEmail = input.HRContactEmail,

                            HRContactNumber = input.HRContactNumber,

                            CreatedOn = DateTime.Now,
                        };

                        await _employeePreviousEmploymentRepository.AddAsync(previousEmployment);
                    }

                    previousEmploymentPairs.Add((input, previousEmployment));
                }

                await _employeePreviousEmploymentRepository.SaveAsync();

                int previousEmploymentDocumentCount = 0;

                foreach (var pair in previousEmploymentPairs)
                {
                    previousEmploymentDocumentCount += await ReplacePreviousEmploymentDocumentAsync(
                        pair.Input.ExperienceLetters,
                        existingEmployee,
                        pair.Entity.Id,
                        "Experience Letter",
                        newFilePaths,
                        deletedFilePaths
                    );

                    previousEmploymentDocumentCount += await ReplacePreviousEmploymentDocumentAsync(
                        pair.Input.RelievingLetters,
                        existingEmployee,
                        pair.Entity.Id,
                        "Relieving Letter",
                        newFilePaths,
                        deletedFilePaths
                    );
                }

                var submittedIds = model
                    .Academics.Where(x => x.Id.HasValue && !removedAcademicIds.Contains(x.Id.Value))
                    .Select(x => x.Id!.Value)
                    .ToHashSet();

                foreach (var academic in existingAcademics.Where(x => !submittedIds.Contains(x.Id)))
                {
                    foreach (var document in academic.Documents)
                    {
                        deletedFilePaths.Add(document.StoragePath);

                        await _employeeDocumentRepository.DeleteAsync(document);
                    }

                    await _employeeAcademicRepository.DeleteAsync(academic);
                }

                var academicPairs =
                    new List<(
                        EmployeeAcademicInputViewModel Input,
                        EmployeeAcademicModel Entity
                    )>();

                foreach (var input in model.Academics)
                {
                    if (!input.Id.HasValue && IsBlankAcademicRow(input))
                    {
                        continue;
                    }
                    EmployeeAcademicModel academic;

                    if (input.Id.HasValue)
                    {
                        academic = existingAcademics.FirstOrDefault(x => x.Id == input.Id.Value)
                            ?? throw new InvalidOperationException("Academic record not found.");

                        academic.QualificationLevel = input.QualificationLevel ?? string.Empty;

                        academic.CourseName = input.CourseName;
                        academic.Specialization = input.Specialization;
                        academic.InstituteName = input.InstituteName;
                        academic.BoardOrUniversity = input.BoardOrUniversity;

                        academic.PassingYear = input.PassingYear;
                        academic.ResultType = input.ResultType;
                        academic.Score = input.Score;
                        academic.Grade = input.Grade;

                        academic.IsHighestQualification = input.IsHighestQualification;

                        await _employeeAcademicRepository.UpdateAsync(academic);
                    }
                    else
                    {
                        academic = new EmployeeAcademicModel
                        {
                            EmployeeId = inputEmployee.Id,
                            QualificationLevel = input.QualificationLevel ?? string.Empty,
                            CourseName = input.CourseName,
                            Specialization = input.Specialization,
                            InstituteName = input.InstituteName,
                            BoardOrUniversity = input.BoardOrUniversity,
                            PassingYear = input.PassingYear,
                            ResultType = input.ResultType,
                            Score = input.Score,
                            Grade = input.Grade,
                            IsHighestQualification = input.IsHighestQualification,
                        };

                        await _employeeAcademicRepository.AddAsync(academic);
                    }

                    academicPairs.Add((input, academic));
                }

                await _employeeAcademicRepository.SaveAsync();

                foreach (var pair in academicPairs)
                {
                    var uploadedFiles = pair.Input.Documents ?? new List<IFormFile>();

                    foreach (var file in pair.Input.Documents ?? new List<IFormFile>())
                    {
                        if (file == null || file.Length == 0)
                        {
                            continue;
                        }

                        var document = await _employeeDocumentService.SaveAsync(
                            file,
                            existingEmployee.EmployeeCode ?? $"EMP{existingEmployee.Id}",
                            pair.Input.DocumentType,
                            User.Identity?.Name
                        );

                        document.EmployeeId = existingEmployee.Id;

                        document.EmployeeAcademicId = pair.Entity.Id;

                        document.DocumentCategory = "Academic";

                        newFilePaths.Add(document.StoragePath);

                        await _employeeDocumentRepository.AddAsync(document);
                    }
                }

                int statutoryUploadCount = await ReplaceFixedDocumentsAsync(
                    model.StatutoryDocuments,
                    existingEmployee,
                    "Statutory",
                    newFilePaths,
                    deletedFilePaths
                );

                int joiningUploadCount = await ReplaceFixedDocumentsAsync(
                    model.JoiningDocuments,
                    existingEmployee,
                    "Joining",
                    newFilePaths,
                    deletedFilePaths
                );

                joiningUploadCount += await SaveFixedDocumentsAsync(
                    BuildOtherJoiningDocumentInputs(model.OtherJoiningDocuments),
                    existingEmployee,
                    "Joining",
                    newFilePaths
                );

                await _employeeRepository.SaveAsync();
                await _employeeAcademicRepository.SaveAsync();
                await _employeeDocumentRepository.SaveAsync();
                await transaction.CommitAsync();

                foreach (var path in deletedFilePaths)
                {
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        await _employeeDocumentService.DeleteAsync(path);
                    }
                }

                int academicUploadCount = academicPairs.Sum(x =>
                    x.Input.Documents?.Count(file => file != null && file.Length > 0) ?? 0
                );

                int totalUploadedDocuments =
                    academicUploadCount
                    + statutoryUploadCount
                    + joiningUploadCount
                    + previousEmploymentDocumentCount;

                TempData["Success"] =
                    totalUploadedDocuments > 0
                        ? $"Employee updated successfully. {totalUploadedDocuments} document(s) uploaded successfully."
                        : "Employee updated successfully.";

                await NotifyEmployeeUserAsync(
                    existingEmployee.Id,
                    "Employee Profile Updated",
                    totalUploadedDocuments > 0
                        ? $"Your employee profile was updated. {totalUploadedDocuments} document(s) were uploaded."
                        : "Your employee profile was updated.",
                    "EmployeeProfileUpdated",
                    "/Employee/Profile",
                    allowDuplicate: true
                );

                return RedirectToAction(nameof(Details), new { id = existingEmployee.Id });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();

                foreach (var path in newFilePaths)
                {
                    await _employeeDocumentService.DeleteAsync(path);
                }

                ModelState.AddModelError("", $"Employee could not be updated: {ex.Message}");

                await ReloadExistingDocumentsAsync(model);
                await LoadExistingFixedDocumentsAsync(model);
                await ReloadExistingPreviousEmploymentDocumentsAsync(model);
                await LoadDropdownsAsync();

                return View(model);
            }
        }

        private async Task<int> ReplacePreviousEmploymentDocumentAsync(
            object experienceLetters,
            EmployeeModel existingEmployee,
            int id,
            string v,
            List<string> newFilePaths,
            List<string> deletedFilePaths
        )
        {
            throw new NotImplementedException();
        }

        [HttpGet]
        [Authorize(Roles = "Admin,HR")]
        public IActionResult Delete(int id)
        {
            var employee = _employeeRepository.Employees.FirstOrDefault(e => e.Id == id);

            if (employee == null)
            {
                return NotFound();
            }

            return View(employee);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var employee = await _employeeRepository.GetByIdAsync(id);

            if (employee == null)
            {
                return NotFound();
            }

            employee.IsActive = false;

            await _employeeRepository.UpdateAsync(employee);
            await _employeeRepository.SaveAsync();

            TempData["Success"] = "Employee deactivated successfully.";

            return RedirectToAction(nameof(Index));
        }

        [HttpGet]
        public JsonResult GetDesignations(int departmentId)
        {
            var designations = _designationRepository
                .Designations.Where(d => d.DepartmentId == departmentId)
                .Select(d => new { id = d.Id, designationName = d.DesignationName })
                .ToList();

            return Json(designations);
        }

        [HttpGet]
        [Authorize(Roles = "Admin,HR,Master")]
        public async Task<IActionResult> Details(int id)
        {
            var employee = await _employeeRepository.GetDetailsAsync(id);

            if (employee == null)
            {
                return NotFound();
            }

            var academics = await _employeeAcademicRepository
                .Academics.AsNoTracking()
                .Include(x => x.Documents)
                .Where(x => x.EmployeeId == id)
                .OrderByDescending(x => x.PassingYear)
                .ToListAsync();

            var fixedDocuments = await _employeeDocumentRepository
                .Documents.AsNoTracking()
                .Where(x =>
                    x.EmployeeId == id
                    && x.EmployeeAcademicId == null
                    && x.EmployeePreviousEmploymentId == null
                )
                .ToListAsync();

            var previousEmployments = await _employeePreviousEmploymentRepository
                .PreviousEmployments.AsNoTracking()
                .Include(x => x.Documents)
                .Where(x => x.EmployeeId == id)
                .OrderByDescending(x => x.EndDate)
                .ToListAsync();

            var model = new EmployeeDetailsViewModel
            {
                Employee = employee,
                Academics = academics,

                StatutoryDocuments = fixedDocuments
                    .Where(x => x.DocumentCategory == "Statutory")
                    .ToList(),

                JoiningDocuments = fixedDocuments
                    .Where(x => x.DocumentCategory == "Joining")
                    .ToList(),

                PreviousEmployments = previousEmployments,
            };

            return View(model);
        }

        private async Task LoadDropdownsAsync()
        {
            ViewBag.Departments = _departmentRepository
                .Departments.OrderBy(d => d.DepartmentName)
                .ToList();

            ViewBag.Designations = _designationRepository
                .Designations.OrderBy(d => d.DesignationName)
                .ToList();

            ViewBag.Users = _userManager
                .Users.Where(x => x.IsActive)
                .OrderBy(x => x.FullName)
                .ToList();

            ViewBag.States = await _locationRepository.GetActiveStatesAsync();
        }

        private static List<EmployeeDocumentInputViewModel> GetStatutoryDocumentInputs()
        {
            return new List<EmployeeDocumentInputViewModel>
            {
                new() { DocumentType = "Aadhaar Card" },
                new() { DocumentType = "PAN Card" },
                new() { DocumentType = "ESIC Document" },
            };
        }

        private static List<EmployeeDocumentInputViewModel> GetJoiningDocumentInputs()
        {
            return new List<EmployeeDocumentInputViewModel>
            {
                new() { DocumentType = "Resume / CV" },
                new() { DocumentType = "Offer Letter" },
                new() { DocumentType = "Appointment Letter" },
                new() { DocumentType = "Joining Form" },
                new() { DocumentType = "Relieving Letter" },
                new() { DocumentType = "Experience Letter" },
                new() { DocumentType = "Salary Slip" },
                new() { DocumentType = "Bank Proof" },
                new() { DocumentType = "Address Proof" },
                new() { DocumentType = "Signed NDA" },
            };
        }

        private static List<EmployeeDocumentInputViewModel> BuildOtherJoiningDocumentInputs(
            IEnumerable<EmployeeDocumentInputViewModel>? inputs
        )
        {
            const string prefix = "Other Joining Document - ";

            return (inputs ?? Enumerable.Empty<EmployeeDocumentInputViewModel>())
                .Where(input =>
                    input.Files != null && input.Files.Any(file => file != null && file.Length > 0)
                )
                .Select(input => new EmployeeDocumentInputViewModel
                {
                    DocumentType = $"{prefix}{input.DocumentType?.Trim()}",
                    Files = input.Files ?? new List<IFormFile>(),
                })
                .ToList();
        }

        private static List<EmployeeDocumentInputViewModel> BuildOtherJoiningDocumentInputs(
            IEnumerable<EmployeeDocumentModel> documents
        )
        {
            const string prefix = "Other Joining Document - ";

            return documents
                .Where(document => document.DocumentType.StartsWith(prefix))
                .GroupBy(document => document.DocumentType)
                .OrderBy(group => group.Min(document => document.UploadedOn))
                .Select(group => new EmployeeDocumentInputViewModel
                {
                    DocumentType = group.Key[prefix.Length..],
                    ExistingDocuments = group.OrderBy(document => document.UploadedOn).ToList(),
                })
                .ToList();
        }

        private void ValidateOtherJoiningDocuments(
            IEnumerable<EmployeeDocumentInputViewModel>? documents
        )
        {
            foreach (
                var (document, index) in (documents ?? []).Select((item, index) => (item, index))
            )
            {
                bool hasFiles =
                    document.Files?.Any(file => file != null && file.Length > 0) == true;

                if (hasFiles && string.IsNullOrWhiteSpace(document.DocumentType))
                {
                    ModelState.AddModelError(
                        $"OtherJoiningDocuments[{index}].DocumentType",
                        "Enter a name for this document."
                    );
                }
            }
        }

        private void RemoveBlankOtherJoiningDocuments(EmployeeFormViewModel model)
        {
            model.OtherJoiningDocuments ??= new List<EmployeeDocumentInputViewModel>();

            for (int i = model.OtherJoiningDocuments.Count - 1; i >= 0; i--)
            {
                var document = model.OtherJoiningDocuments[i];

                bool hasFiles =
                    document.Files?.Any(file => file != null && file.Length > 0) == true;

                if (!string.IsNullOrWhiteSpace(document.DocumentType) || hasFiles)
                    continue;

                ModelState.Remove($"OtherJoiningDocuments[{i}].DocumentType");
                ModelState.Remove($"OtherJoiningDocuments[{i}].Files");

                model.OtherJoiningDocuments.RemoveAt(i);
            }
        }

        // Excel Export
        [HttpGet]
        [Authorize(Roles = "Admin,HR")]
        public IActionResult Export()
        {
            var employees = _employeeRepository
                .Employees.Include(e => e.Department)
                .Include(e => e.Designation)
                .OrderBy(e => e.EmployeeCode)
                .ToList();

            using var workbook = new XLWorkbook();

            var worksheet = workbook.Worksheets.Add("Employees");

            worksheet.Cell("A1").Value = "Employee Code";
            worksheet.Cell("B1").Value = "Employee Name";
            worksheet.Cell("C1").Value = "Department";
            worksheet.Cell("D1").Value = "Designation";
            worksheet.Cell("E1").Value = "Mobile Number";
            worksheet.Cell("F1").Value = "Official Email";
            worksheet.Cell("G1").Value = "Joining Date";
            worksheet.Cell("H1").Value = "Status";

            var headerRange = worksheet.Range("A1:H1");

            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = XLColor.LightBlue;

            worksheet.Cell(1, 1).Value = "Employee Code";
            worksheet.Cell(1, 2).Value = "Employee Name";
            worksheet.Cell(1, 3).Value = "Department";
            worksheet.Cell(1, 4).Value = "Designation";
            worksheet.Cell(1, 5).Value = "Mobile Number";
            worksheet.Cell(1, 6).Value = "Official Email";
            worksheet.Cell(1, 7).Value = "Joining Date";
            worksheet.Cell(1, 8).Value = "Status";

            int row = 2;

            foreach (var employee in employees)
            {
                worksheet.Cell(row, 1).Value = employee.EmployeeCode;

                worksheet.Cell(row, 2).Value = employee.FullName;

                worksheet.Cell(row, 3).Value = employee.Department?.DepartmentName;

                worksheet.Cell(row, 4).Value = employee.Designation?.DesignationName;

                worksheet.Cell(row, 5).Value = employee.MobileNumber;

                worksheet.Cell(row, 6).Value = employee.OfficialEmail;

                if (employee.JoiningDate >= new DateTime(1900, 1, 1))
                {
                    worksheet.Cell(row, 7).Value = employee.JoiningDate;

                    worksheet.Cell(row, 7).Style.DateFormat.Format = "dd-MM-yyyy";
                }
                else
                {
                    worksheet.Cell(row, 7).Value = "";
                }

                worksheet.Cell(row, 8).Value = employee.IsActive ? "Active" : "Inactive";

                row++;
            }

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();

            workbook.SaveAs(stream);

            return File(
                stream.ToArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"Employees_{DateTime.Now:yyyyMMddHHmmss}.xlsx"
            );
        }

        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Dashboard()
        {
            DateTime today = DateTime.Today;
            DateTime monthStart = new(today.Year, today.Month, 1);
            DateTime nextMonth = monthStart.AddMonths(1);
            DateTime exitWindowEnd = today.AddDays(30);

            int financialYearStartYear = today.Month >= 4 ? today.Year : today.Year - 1;

            DateTime fyStart = new(financialYearStartYear, 4, 1);
            DateTime fyEnd = fyStart.AddYears(1);

            var employees = await _employeeRepository
                .Employees.AsNoTracking()
                .Include(x => x.Department)
                .Include(x => x.Designation)
                .Include(x => x.Documents)
                .ToListAsync();

            var model = new EmployeeDashboardViewModel
            {
                Today = today,
                FinancialYear =
                    $"{financialYearStartYear}-{(financialYearStartYear + 1).ToString()[2..]}",
            };

            model.Headcount.TotalEmployees = employees.Count;
            model.Headcount.ActiveEmployees = employees.Count(x => x.IsActive);
            model.Headcount.InactiveEmployees = employees.Count(x => !x.IsActive);
            model.Headcount.JoinedThisMonth = employees.Count(x =>
                x.JoiningDate >= monthStart && x.JoiningDate < nextMonth
            );

            model.Headcount.JoinedThisFinancialYear = employees.Count(x =>
                x.JoiningDate >= fyStart && x.JoiningDate < fyEnd
            );

            model.Headcount.UpcomingExits = employees.Count(x =>
                x.LastWorkingDate.HasValue
                && x.LastWorkingDate.Value >= today
                && x.LastWorkingDate.Value <= exitWindowEnd
            );

            model.Compliance.MissingPan = employees.Count(x => string.IsNullOrWhiteSpace(x.PanNo));

            model.Compliance.MissingAadhaar = employees.Count(x =>
                string.IsNullOrWhiteSpace(x.AadhaarNo)
            );

            model.Compliance.MissingUan = employees.Count(x => string.IsNullOrWhiteSpace(x.UanNo));

            model.Compliance.MissingEsic = employees.Count(x =>
                string.IsNullOrWhiteSpace(x.EsicNo)
            );

            model.Compliance.MissingOfficialEmail = employees.Count(x =>
                string.IsNullOrWhiteSpace(x.OfficialEmail)
            );

            model.Compliance.MissingMobileNumber = employees.Count(x =>
                string.IsNullOrWhiteSpace(x.MobileNumber)
            );

            model.Compliance.EmployeesWithoutDocuments = employees.Count(x =>
                x.Documents == null || !x.Documents.Any()
            );

            model.DepartmentBuckets = BuildEmployeeBuckets(
                employees
                    .Where(x => x.IsActive)
                    .GroupBy(x => x.Department?.DepartmentName ?? "Unassigned")
                    .Select(x => new EmployeeDashboardBucket
                    {
                        Label = x.Key,
                        Count = x.Count(),
                        CssClass = "bucket-info",
                    })
                    .OrderByDescending(x => x.Count)
                    .Take(6)
                    .ToList()
            );

            model.EmploymentTypeBuckets = BuildEmployeeBuckets(
                employees
                    .Where(x => x.IsActive)
                    .GroupBy(x =>
                        string.IsNullOrWhiteSpace(x.EmploymentType) ? "Not Set" : x.EmploymentType
                    )
                    .Select(x => new EmployeeDashboardBucket
                    {
                        Label = x.Key,
                        Count = x.Count(),
                        CssClass = "bucket-success",
                    })
                    .OrderByDescending(x => x.Count)
                    .ToList()
            );

            model.GenderBuckets = BuildEmployeeBuckets(
                employees
                    .Where(x => x.IsActive)
                    .GroupBy(x => string.IsNullOrWhiteSpace(x.Gender) ? "Not Set" : x.Gender)
                    .Select(x => new EmployeeDashboardBucket
                    {
                        Label = x.Key,
                        Count = x.Count(),
                        CssClass = "bucket-warning",
                    })
                    .OrderByDescending(x => x.Count)
                    .ToList()
            );

            model.RecentEmployees = employees
                .OrderByDescending(x => x.Id)
                .Take(5)
                .Select(ToEmployeeDashboardListItem)
                .ToList();

            model.UpcomingExits = employees
                .Where(x =>
                    x.LastWorkingDate.HasValue
                    && x.LastWorkingDate.Value >= today
                    && x.LastWorkingDate.Value <= exitWindowEnd
                )
                .OrderBy(x => x.LastWorkingDate)
                .Take(5)
                .Select(x =>
                {
                    var item = ToEmployeeDashboardListItem(x);
                    item.Meta = x.LastWorkingDate?.ToString("dd-MMM-yyyy");
                    item.Badge = "Exit";
                    return item;
                })
                .ToList();

            model.MissingComplianceEmployees = employees
                .Where(x =>
                    string.IsNullOrWhiteSpace(x.PanNo)
                    || string.IsNullOrWhiteSpace(x.AadhaarNo)
                    || string.IsNullOrWhiteSpace(x.UanNo)
                    || string.IsNullOrWhiteSpace(x.EsicNo)
                    || string.IsNullOrWhiteSpace(x.OfficialEmail)
                    || string.IsNullOrWhiteSpace(x.MobileNumber)
                )
                .OrderBy(x => x.EmployeeCode)
                .Take(5)
                .Select(x =>
                {
                    var item = ToEmployeeDashboardListItem(x);
                    item.Meta = "Missing profile details";
                    item.Badge = "Review";
                    return item;
                })
                .ToList();

            model.EmployeesWithoutDocuments = employees
                .Where(x => x.Documents == null || !x.Documents.Any())
                .OrderBy(x => x.EmployeeCode)
                .Take(5)
                .Select(x =>
                {
                    var item = ToEmployeeDashboardListItem(x);
                    item.Meta = "No documents uploaded";
                    item.Badge = "Docs";
                    return item;
                })
                .ToList();

            return View(model);
        }

        [Authorize(Roles = "Employee,Admin,HR,Master")]
        [HttpGet]
        public async Task<IActionResult> MyDashboard()
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .Include(x => x.Department)
                .Include(x => x.Designation)
                .FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);

            if (employee == null)
            {
                TempData["Error"] = "Employee profile is not linked with this user account.";
                return RedirectToAction("Profile", "Account");
            }

            bool isProjectManager = await _context.Projects.AnyAsync(p =>
                p.ProjectManagerId == employee.Id && p.IsActive
            );

            var managedProjects = await _context
                .Projects.AsNoTracking()
                .Where(p => p.ProjectManagerId == employee.Id && p.IsActive)
                .OrderBy(p => p.ProjectCode)
                .ToListAsync();

            var managedProjectIds = managedProjects.Select(x => x.Id).ToList();

            var managedProjectOpenTaskCounts = await _context
                .ProjectTasks.AsNoTracking()
                .Where(t =>
                    t.IsActive && managedProjectIds.Contains(t.ProjectId) && t.Status != "Completed"
                )
                .GroupBy(t => t.ProjectId)
                .ToDictionaryAsync(g => g.Key, g => g.Count());

            var today = DateTime.Today;
            var monthStart = new DateTime(today.Year, today.Month, 1);
            var nextMonth = monthStart.AddMonths(1);
            var upcomingEnd = today.AddDays(14);

            var todayAttendance = await _context
                .Attendances.AsNoTracking()
                .FirstOrDefaultAsync(x =>
                    x.EmployeeId == employee.Id && x.AttendanceDate.Date == today
                );

            var latestSalary = await _context
                .SalaryRecords.AsNoTracking()
                .Where(x => x.EmployeeId == employee.Id)
                .OrderByDescending(x => x.Year)
                .ThenByDescending(x => x.Month)
                .FirstOrDefaultAsync();

            var projectMemberships = await _context
                .ProjectMembers.AsNoTracking()
                .Include(x => x.Project)
                .Where(x =>
                    x.EmployeeId == employee.Id
                    && x.IsActive
                    && x.Project != null
                    && x.Project.IsActive
                )
                .ToListAsync();

            var projectIds = projectMemberships.Select(x => x.ProjectId).Distinct().ToList();

            var assignedTasks = await _context
                .ProjectTasks.AsNoTracking()
                .Include(x => x.Project)
                .Where(x => x.IsActive && x.AssignedEmployeeId == employee.Id)
                .OrderBy(x => x.DueDate ?? DateTime.MaxValue)
                .Take(6)
                .ToListAsync();

            var upcomingMeetings = await _context
                .ProjectMeetings.AsNoTracking()
                .Include(x => x.Project)
                .Include(x => x.Attendees)
                .Where(x =>
                    x.IsActive
                    && x.MeetingDate.Date >= today
                    && x.MeetingDate.Date <= upcomingEnd
                    && !string.Equals(x.MeetingStatus, "Cancelled")
                    && (
                        projectIds.Contains(x.ProjectId)
                        || x.Attendees.Any(a => a.EmployeeId == employee.Id)
                    )
                )
                .OrderBy(x => x.MeetingDate)
                .ThenBy(x => x.StartTime)
                .Take(6)
                .ToListAsync();

            var compOffCredits = await _context
                .CompOffCredits.AsNoTracking()
                .Where(x => x.EmployeeId == employee.Id)
                .ToListAsync();

            DateTime fyStart =
                today.Month >= 4
                    ? new DateTime(today.Year, 4, 1)
                    : new DateTime(today.Year - 1, 4, 1);

            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            var leaveBalanceRecord = await _context
                .LeaveBalances.AsNoTracking()
                .FirstOrDefaultAsync(b =>
                    b.EmployeeId == employee.Id && b.LeaveYear == fyStart.Year
                );

            decimal carryForwardDays = leaveBalanceRecord?.CarryForwardDays ?? 0m;
            decimal proratedPaidLeaveEntitlement = 0m;
            decimal accruedToDate = 0m;

            for (int m = 0; m < 12; m++)
            {
                DateTime mStart = fyStart.AddMonths(m);
                DateTime mEnd = mStart.AddMonths(1).AddDays(-1);
                if (employee.JoiningDate.Date > mEnd)
                {
                    continue;
                }

                decimal credit =
                    employee.JoiningDate.Date >= mStart && employee.JoiningDate.Date <= mEnd
                        ? (employee.JoiningDate.Day > 15 ? 1m : 1.5m)
                        : 1.5m;

                proratedPaidLeaveEntitlement += credit;
                if (mStart <= today)
                {
                    accruedToDate += credit;
                }
            }

            proratedPaidLeaveEntitlement = Math.Min(18m, proratedPaidLeaveEntitlement);
            accruedToDate = Math.Min(18m, accruedToDate);

            decimal paidLeaveUsed = await _context
                .LeaveApplications.AsNoTracking()
                .Include(x => x.LeaveType)
                .Where(x =>
                    x.EmployeeId == employee.Id
                    && x.Status == "Approved"
                    && x.FromDate.Date >= fyStart.Date
                    && x.FromDate.Date <= fyEnd.Date
                    && (
                        x.LeaveType == null
                        || x.LeaveType.LeaveCode == null
                        || (x.LeaveType.LeaveCode != "COMP" && x.LeaveType.LeaveCode != "BDL")
                    )
                )
                .SumAsync(x => (decimal?)x.PaidDays)
                ?? 0m;

            decimal pendingPaidLeaveRequested = await _context
                .LeaveApplications.AsNoTracking()
                .Include(x => x.LeaveType)
                .Where(x =>
                    x.EmployeeId == employee.Id
                    && x.Status == "Pending"
                    && x.FromDate.Date >= fyStart.Date
                    && x.FromDate.Date <= fyEnd.Date
                    && (
                        x.LeaveType == null
                        || x.LeaveType.LeaveCode == null
                        || (x.LeaveType.LeaveCode != "COMP" && x.LeaveType.LeaveCode != "BDL")
                    )
                )
                .SumAsync(x => (decimal?)x.NumberOfDays)
                ?? 0m;

            decimal balanceBeforePending = Math.Max(
                0,
                carryForwardDays + proratedPaidLeaveEntitlement - paidLeaveUsed
            );

            decimal currentBeforePending = Math.Max(
                0,
                carryForwardDays + accruedToDate - paidLeaveUsed
            );

            decimal pendingPaidLeaveReserved = Math.Min(
                pendingPaidLeaveRequested,
                balanceBeforePending
            );

            decimal paidLeaveBalance = Math.Max(0, balanceBeforePending - pendingPaidLeaveReserved);
            decimal currentPaidLeaveBalance = Math.Max(
                0,
                currentBeforePending - pendingPaidLeaveReserved
            );
            var model = new EmployeeMyDashboardViewModel
            {
                EmployeeId = employee.Id,
                EmployeeName = employee.FullName,
                EmployeeCode = employee.EmployeeCode ?? string.Empty,
                DepartmentName = employee.Department?.DepartmentName,
                DesignationName = employee.Designation?.DesignationName,
                EmploymentType = employee.EmploymentType,
                IsProjectManager = isProjectManager,

                Attendance = new EmployeeTodayAttendanceCard
                {
                    IsMarked = todayAttendance != null,
                    Status = todayAttendance?.Status ?? "Not Marked",
                    CheckInTime = todayAttendance?.CheckInTime,
                    CheckOutTime = todayAttendance?.CheckOutTime,
                    WorkingHours = todayAttendance?.WorkingHours ?? 0,
                },

                Leave = new EmployeeLeaveCard
                {
                    PendingApplications = await _context.LeaveApplications.CountAsync(x =>
                        x.EmployeeId == employee.Id && x.Status == "Pending"
                    ),

                    ApprovedThisMonth = await _context.LeaveApplications.CountAsync(x =>
                        x.EmployeeId == employee.Id
                        && x.Status == "Approved"
                        && x.FromDate >= monthStart
                        && x.FromDate < nextMonth
                    ),

                    AvailableBalance = paidLeaveBalance,
                    CurrentBalance = currentPaidLeaveBalance,

                    PendingPaidLeaveReserved = pendingPaidLeaveReserved,

                    PendingCompOff = await _context.CompOffCredits.CountAsync(x =>
                        x.EmployeeId == employee.Id && x.Status == "Pending"
                    ),

                    AvailableCompOff = compOffCredits
                        .Where(x => x.Status == "Approved" && x.ExpiryDate >= today)
                        .Sum(x => x.CreditDays - x.UsedDays),
                },

                Salary =
                    latestSalary == null
                        ? new EmployeeSalaryCard()
                        : new EmployeeSalaryCard
                        {
                            SalaryRecordId = latestSalary.Id,
                            Month = latestSalary.Month,
                            Year = latestSalary.Year,
                            NetSalary = latestSalary.NetSalary,
                            PaymentStatus = latestSalary.PaymentStatus,
                            IsPayslipReleased = latestSalary.IsPayslipReleased,
                        },

                AssignedTasks = assignedTasks
                    .Select(x => new EmployeeDashboardTaskItem
                    {
                        TaskId = x.Id,
                        ProjectId = x.ProjectId,
                        TaskTitle = x.TaskTitle,
                        ProjectName = x.Project?.ProjectName,
                        Status = x.Status,
                        Priority = x.Priority,
                        DueDate = x.DueDate,
                        ProgressPercent = x.ProgressPercent,
                        IsOverdue =
                            x.DueDate.HasValue
                            && x.DueDate.Value.Date < today
                            && x.Status != "Completed",
                    })
                    .ToList(),

                UpcomingMeetings = upcomingMeetings
                    .Select(x => new EmployeeDashboardMeetingItem
                    {
                        MeetingId = x.Id,
                        ProjectId = x.ProjectId,
                        MeetingTitle = x.MeetingTitle,
                        ProjectName = x.Project?.ProjectName,
                        MeetingDate = x.MeetingDate,
                        StartTime = x.StartTime,
                        MeetingStatus = x.MeetingStatus,
                    })
                    .ToList(),

                MyProjects = projectMemberships
                    .Select(x => new EmployeeDashboardProjectItem
                    {
                        ProjectId = x.ProjectId,
                        ProjectCode = x.Project?.ProjectCode ?? string.Empty,
                        ProjectName = x.Project?.ProjectName ?? string.Empty,
                        RoleInProject = x.RoleInProject,
                        Status = x.Project?.Status ?? "-",
                        OpenTaskCount = assignedTasks.Count(t =>
                            t.ProjectId == x.ProjectId && t.Status != "Completed"
                        ),
                    })
                    .ToList(),

                ManagedProjects = managedProjects
                    .Select(x => new EmployeeDashboardProjectItem
                    {
                        ProjectId = x.Id,
                        ProjectCode = x.ProjectCode,
                        ProjectName = x.ProjectName,
                        RoleInProject = "Project Manager",
                        Status = x.Status,
                        OpenTaskCount = managedProjectOpenTaskCounts.GetValueOrDefault(x.Id, 0),
                    })
                    .ToList(),
            };

            return View(model);
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> Profile()
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = await _employeeRepository
                .Employees.Include(x => x.Department)
                .Include(x => x.Designation)
                .Include(x => x.ApplicationUser)
                .FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);

            if (employee == null)
            {
                TempData["Error"] = "Employee profile not found.";

                return RedirectToAction("Index", "Attendance");
            }

            var academics = await _employeeAcademicRepository
                .Academics.AsNoTracking()
                .Include(x => x.Documents)
                .Where(x => x.EmployeeId == employee.Id)
                .OrderByDescending(x => x.PassingYear)
                .ToListAsync();

            var fixedDocuments = await _employeeDocumentRepository
                .Documents.AsNoTracking()
                .Where(x =>
                    x.EmployeeId == employee.Id
                    && x.EmployeeAcademicId == null
                    && x.EmployeePreviousEmploymentId == null
                )
                .ToListAsync();

            var previousEmployments = await _employeePreviousEmploymentRepository
                .PreviousEmployments.AsNoTracking()
                .Include(x => x.Documents)
                .Where(x => x.EmployeeId == employee.Id)
                .OrderByDescending(x => x.EndDate)
                .ToListAsync();

            var model = new EmployeeDetailsViewModel
            {
                Employee = employee,
                Academics = academics,
                StatutoryDocuments = fixedDocuments
                    .Where(x => x.DocumentCategory == "Statutory")
                    .ToList(),
                JoiningDocuments = fixedDocuments
                    .Where(x => x.DocumentCategory == "Joining")
                    .ToList(),
                PreviousEmployments = previousEmployments,
            };

            return View(model);
        }

        [HttpGet]
        [Authorize(Roles = "Admin,HR,Employee")]
        public async Task<IActionResult> DownloadDocument(int id)
        {
            var document = await _employeeDocumentRepository
                .Documents.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == id);

            if (document == null)
            {
                return NotFound();
            }

            bool isAdminOrHr = User.IsInRole("Admin") || User.IsInRole("HR");

            if (!isAdminOrHr)
            {
                var user = await _userManager.GetUserAsync(User);

                if (user == null)
                {
                    return Forbid();
                }

                var employee = await _employeeRepository
                    .Employees.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);

                if (employee == null || document.EmployeeId != employee.Id)
                {
                    return Forbid();
                }
            }

            string filePath;

            try
            {
                filePath = _employeeDocumentService.GetAbsolutePath(document.StoragePath);
            }
            catch (InvalidOperationException)
            {
                return NotFound();
            }

            if (!System.IO.File.Exists(filePath))
            {
                return NotFound();
            }

            return PhysicalFile(
                filePath,
                document.ContentType ?? "application/octet-stream",
                document.OriginalFileName
            );
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> UploadDocumentAjax(
            int employeeId,
            string category,
            string documentType,
            IFormFile file
        )
        {
            if (file == null || file.Length == 0)
            {
                return Json(
                    new { success = false, message = "Please select a valid file to upload." }
                );
            }

            var employee = await _employeeRepository.GetByIdAsync(employeeId);
            if (employee == null)
            {
                return Json(new { success = false, message = "Employee record not found." });
            }

            if (string.IsNullOrWhiteSpace(documentType))
            {
                return Json(new { success = false, message = "Document type name is required." });
            }

            try
            {
                string employeeCode = employee.EmployeeCode ?? $"EMP{employee.Id}";

                var document = await _employeeDocumentService.SaveAsync(
                    file,
                    employeeCode,
                    documentType.Trim(),
                    User.Identity?.Name
                );

                document.EmployeeId = employee.Id;
                document.DocumentCategory = category;

                await _employeeDocumentRepository.AddAsync(document);
                await _employeeDocumentRepository.SaveAsync();

                await NotifyEmployeeUserAsync(
                    employee.Id,
                    "Document Uploaded",
                    $"{document.DocumentType} document was uploaded to your profile.",
                    "EmployeeDocumentUploaded",
                    "/Employee/Profile",
                    allowDuplicate: true
                );

                return Json(
                    new
                    {
                        success = true,
                        message = $"{document.DocumentType} uploaded successfully.",
                        documentId = document.Id,
                        fileName = document.OriginalFileName,
                    }
                );
            }
            catch (InvalidOperationException ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[EmployeeController] Upload error for employee {employeeId}: {ex.Message}"
                );
                return Json(
                    new
                    {
                        success = false,
                        message = "An error occurred while uploading the file. Please try again.",
                    }
                );
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> DeleteDocument(int id, int employeeId)
        {
            var document = await _employeeDocumentRepository.Documents.FirstOrDefaultAsync(x =>
                x.Id == id
            );

            if (document == null)
            {
                return NotFound();
            }

            if (document.EmployeeId != employeeId)
            {
                return Forbid();
            }

            try
            {
                _employeeDocumentService.GetAbsolutePath(document.StoragePath);
            }
            catch (InvalidOperationException)
            {
                return NotFound();
            }

            string storagePath = document.StoragePath;

            await _employeeDocumentRepository.DeleteAsync(document);
            await _employeeDocumentRepository.SaveAsync();

            await _employeeDocumentService.DeleteAsync(storagePath);

            TempData["Success"] = "Document deleted successfully.";

            await NotifyEmployeeUserAsync(
                employeeId,
                "Employee Document Deleted",
                $"{document.DocumentType} document was deleted from your profile.",
                "EmployeeDocumentDeleted",
                "/Employee/Profile",
                allowDuplicate: true
            );

            return RedirectToAction(nameof(Details), new { id = employeeId });
        }

        private async Task NotifyEmployeeUserAsync(
            int employeeId,
            string title,
            string message,
            string notificationType,
            string actionUrl,
            bool allowDuplicate = false
        )
        {
            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == employeeId);

            if (string.IsNullOrWhiteSpace(employee?.ApplicationUserId))
            {
                return;
            }

            if (
                !allowDuplicate
                && await _notificationService.ExistsAsync(
                    employee.ApplicationUserId,
                    notificationType,
                    "Employee",
                    employeeId
                )
            )
            {
                return;
            }

            await _notificationService.CreateAsync(
                employee.ApplicationUserId,
                title,
                message,
                notificationType,
                "Employee",
                employeeId,
                actionUrl
            );
        }

        private async Task ReloadExistingDocumentsAsync(EmployeeFormViewModel model)
        {
            foreach (var academic in model.Academics.Where(x => x.Id.HasValue))
            {
                academic.ExistingDocuments = await _employeeDocumentRepository
                    .Documents.AsNoTracking()
                    .Where(x =>
                        x.EmployeeId == model.Employee.Id && x.EmployeeAcademicId == academic.Id
                    )
                    .ToListAsync();
            }
        }

        private static List<EmployeeDocumentInputViewModel> RestoreDocumentInputs(
            List<EmployeeDocumentInputViewModel>? submittedDocuments,
            List<EmployeeDocumentInputViewModel> defaultDocuments
        )
        {
            submittedDocuments ??= new List<EmployeeDocumentInputViewModel>();

            foreach (var defaultDocument in defaultDocuments)
            {
                var submittedDocument = submittedDocuments.FirstOrDefault(x =>
                    x.DocumentType == defaultDocument.DocumentType
                );

                if (submittedDocument == null)
                {
                    submittedDocuments.Add(defaultDocument);
                }
            }

            return submittedDocuments;
        }

        private bool HasValidFileSignature(IFormFile file, string extension)
        {
            if (file == null || file.Length == 0)
                return false;

            byte[] expectedSignature = extension.ToLowerInvariant() switch
            {
                ".pdf" => new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D },
                ".jpg" or ".jpeg" => new byte[] { 0xFF, 0xD8, 0xFF },
                ".png" => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A },
                _ => Array.Empty<byte>(),
            };

            if (expectedSignature.Length == 0 || file.Length < expectedSignature.Length)
            {
                return false;
            }

            using var stream = file.OpenReadStream();

            byte[] actualSignature = new byte[expectedSignature.Length];
            int totalBytesRead = 0;

            while (totalBytesRead < actualSignature.Length)
            {
                int bytesRead = stream.Read(
                    actualSignature,
                    totalBytesRead,
                    actualSignature.Length - totalBytesRead
                );

                if (bytesRead == 0)
                    return false;

                totalBytesRead += bytesRead;
            }

            return actualSignature.SequenceEqual(expectedSignature);
        }

        private void ValidateFixedPdfDocuments(
            List<EmployeeDocumentInputViewModel>? documents,
            string modelKey
        )
        {
            if (documents == null)
                return;

            const long maximumFileSize = 5 * 1024 * 1024;

            var allowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".pdf",
                ".jpg",
                ".jpeg",
                ".png",
            };

            for (int i = 0; i < documents.Count; i++)
            {
                var input = documents[i];

                foreach (var file in input.Files ?? new List<IFormFile>())
                {
                    if (file == null || file.Length == 0)
                        continue;

                    string fileKey = $"{modelKey}[{i}].Files";
                    string extension = Path.GetExtension(file.FileName);

                    if (!allowedExtensions.Contains(extension))
                    {
                        ModelState.AddModelError(
                            fileKey,
                            $"{input.DocumentType} must be a PDF, JPG, JPEG or PNG file."
                        );
                        continue;
                    }

                    if (file.Length > maximumFileSize)
                    {
                        ModelState.AddModelError(
                            fileKey,
                            $"{input.DocumentType} cannot exceed 5 MB."
                        );
                        continue;
                    }

                    if (!HasValidFileSignature(file, extension))
                    {
                        ModelState.AddModelError(
                            fileKey,
                            $"{input.DocumentType} does not contain a valid {extension.ToUpperInvariant()} file."
                        );
                    }
                }
            }
        }

        private async Task<int> SaveFixedDocumentsAsync(
            List<EmployeeDocumentInputViewModel>? documentInputs,
            EmployeeModel employee,
            string documentCategory,
            List<string> storedFiles
        )
        {
            if (documentInputs == null)
                return 0;

            int uploadedCount = 0;

            foreach (var input in documentInputs)
            {
                foreach (var file in input.Files ?? new List<IFormFile>())
                {
                    if (file == null || file.Length == 0)
                        continue;

                    var document = await _employeeDocumentService.SaveAsync(
                        file,
                        employee.EmployeeCode ?? $"EMP{employee.Id}",
                        input.DocumentType,
                        User.Identity?.Name
                    );

                    document.EmployeeId = employee.Id;
                    document.EmployeeAcademicId = null;
                    document.DocumentCategory = documentCategory;

                    storedFiles.Add(document.StoragePath);

                    await _employeeDocumentRepository.AddAsync(document);
                    uploadedCount++;
                }
            }

            return uploadedCount;
        }

        private static List<EmployeeDocumentInputViewModel> BuildFixedDocumentInputs(
            List<EmployeeDocumentInputViewModel> defaults,
            IEnumerable<EmployeeDocumentModel> existingDocuments
        )
        {
            var existingList = existingDocuments.ToList();

            foreach (var item in defaults)
            {
                item.ExistingDocuments = existingList
                    .Where(x => x.DocumentType == item.DocumentType)
                    .ToList();
            }

            return defaults;
        }

        private async Task LoadExistingFixedDocumentsAsync(EmployeeFormViewModel model)
        {
            var existingDocuments = await _context
                .EmployeeDocuments.AsNoTracking()
                .Where(x => x.EmployeeId == model.Employee.Id && x.EmployeeAcademicId == null)
                .ToListAsync();

            model.StatutoryDocuments = BuildFixedDocumentInputs(
                RestoreDocumentInputs(model.StatutoryDocuments, GetStatutoryDocumentInputs()),
                existingDocuments.Where(x => x.DocumentCategory == "Statutory")
            );

            model.JoiningDocuments = BuildFixedDocumentInputs(
                RestoreDocumentInputs(model.JoiningDocuments, GetJoiningDocumentInputs()),
                existingDocuments.Where(x => x.DocumentCategory == "Joining")
            );

            model.OtherJoiningDocuments = BuildOtherJoiningDocumentInputs(
                existingDocuments.Where(x =>
                    x.DocumentCategory == "Joining"
                    && x.DocumentType.StartsWith("Other Joining Document - ")
                )
            );

            if (!model.OtherJoiningDocuments.Any())
            {
                model.OtherJoiningDocuments.Add(new EmployeeDocumentInputViewModel());
            }
        }

        private async Task<int> ReplaceFixedDocumentsAsync(
            List<EmployeeDocumentInputViewModel>? inputs,
            EmployeeModel employee,
            string category,
            List<string> newlyStoredFiles,
            List<string> deletedFilePaths
        )
        {
            return await SaveFixedDocumentsAsync(inputs, employee, category, newlyStoredFiles);
        }

        private void ValidatePreviousEmployments(
            List<EmployeePreviousEmploymentInputViewModel> employments
        )
        {
            const long maximumFileSize = 5 * 1024 * 1024;

            for (int i = 0; i < employments.Count; i++)
            {
                var employment = employments[i];

                bool hasExperienceFiles =
                    employment.ExperienceLetters?.Any(file => file != null && file.Length > 0)
                    == true;

                bool hasRelievingFiles =
                    employment.RelievingLetters?.Any(file => file != null && file.Length > 0)
                    == true;

                bool rowIsEmpty =
                    string.IsNullOrWhiteSpace(employment.CompanyName)
                    && !employment.StartDate.HasValue
                    && !employment.EndDate.HasValue
                    && !hasExperienceFiles
                    && !hasRelievingFiles;

                if (rowIsEmpty)
                    continue;

                if (string.IsNullOrWhiteSpace(employment.CompanyName))
                    ModelState.AddModelError(
                        $"PreviousEmployments[{i}].CompanyName",
                        "Company name is required."
                    );

                if (!employment.StartDate.HasValue)
                    ModelState.AddModelError(
                        $"PreviousEmployments[{i}].StartDate",
                        "Start date is required."
                    );

                if (!employment.EndDate.HasValue)
                    ModelState.AddModelError(
                        $"PreviousEmployments[{i}].EndDate",
                        "End date is required."
                    );

                if (
                    employment.StartDate.HasValue
                    && employment.EndDate.HasValue
                    && employment.EndDate < employment.StartDate
                )
                {
                    ModelState.AddModelError(
                        $"PreviousEmployments[{i}].EndDate",
                        "End date cannot be before start date."
                    );
                }

                ValidatePreviousEmploymentPdfs(
                    employment.ExperienceLetters,
                    $"PreviousEmployments[{i}].ExperienceLetters",
                    "Experience Letter",
                    maximumFileSize
                );

                ValidatePreviousEmploymentPdfs(
                    employment.RelievingLetters,
                    $"PreviousEmployments[{i}].RelievingLetters",
                    "Relieving Letter",
                    maximumFileSize
                );
            }
        }

        private void ValidatePreviousEmploymentPdfs(
            List<IFormFile>? files,
            string modelKey,
            string documentType,
            long employmentIndex
        )
        {
            if (files == null)
                return;

            const long maximumFileSize = 5 * 1024 * 1024;

            foreach (var file in files)
            {
                if (file == null || file.Length == 0)
                    continue;

                if (file.Length > maximumFileSize)
                {
                    ModelState.AddModelError(modelKey, $"{documentType} cannot exceed 5 MB.");
                    continue;
                }

                string extension = Path.GetExtension(file.FileName);

                if (!string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    ModelState.AddModelError(modelKey, $"{documentType} must be a PDF file.");
                    continue;
                }

                if (!HasValidFileSignature(file, extension))
                {
                    ModelState.AddModelError(
                        modelKey,
                        $"{documentType} does not contain a valid PDF file."
                    );
                }
            }
        }

        private async Task<int> SavePreviousEmploymentDocumentsAsync(
            List<IFormFile>? files,
            EmployeeModel employee,
            int previousEmploymentId,
            string documentType,
            List<string> storedFiles
        )
        {
            int uploadedCount = 0;

            foreach (var file in files ?? new List<IFormFile>())
            {
                if (file == null || file.Length == 0)
                    continue;

                var document = await _employeeDocumentService.SaveAsync(
                    file,
                    employee.EmployeeCode ?? $"EMP{employee.Id}",
                    documentType,
                    User.Identity?.Name
                );

                document.EmployeeId = employee.Id;
                document.EmployeeAcademicId = null;
                document.EmployeePreviousEmploymentId = previousEmploymentId;
                document.DocumentCategory = "PreviousEmployment";

                storedFiles.Add(document.StoragePath);

                await _employeeDocumentRepository.AddAsync(document);
                uploadedCount++;
            }

            return uploadedCount;
        }

        private async Task ReloadExistingPreviousEmploymentDocumentsAsync(
            EmployeeFormViewModel model
        )
        {
            model.PreviousEmployments ??= new List<EmployeePreviousEmploymentInputViewModel>();

            foreach (var employment in model.PreviousEmployments.Where(x => x.Id.HasValue))
            {
                int employmentId = employment.Id!.Value;

                var documents = await _employeeDocumentRepository
                    .Documents.AsNoTracking()
                    .Where(x =>
                        x.EmployeeId == model.Employee.Id
                        && x.EmployeePreviousEmploymentId == employmentId
                        && x.DocumentCategory == "PreviousEmployment"
                    )
                    .ToListAsync();

                employment.ExistingExperienceLetters = documents
                    .Where(x => x.DocumentType == "Experience Letter")
                    .ToList();

                employment.ExistingRelievingLetters = documents
                    .Where(x => x.DocumentType == "Relieving Letter")
                    .ToList();
            }
        }

        private async Task<int> ReplacePreviousEmploymentDocumentAsync(
            List<IFormFile>? files,
            EmployeeModel employee,
            int previousEmploymentId,
            string documentType,
            List<string> newFilePaths,
            List<string> deletedFilePaths
        )
        {
            return await SavePreviousEmploymentDocumentsAsync(
                files,
                employee,
                previousEmploymentId,
                documentType,
                newFilePaths
            );
        }

        private static List<EmployeeDashboardBucket> BuildEmployeeBuckets(
            List<EmployeeDashboardBucket> buckets
        )
        {
            int total = buckets.Sum(x => x.Count);

            foreach (var bucket in buckets)
            {
                bucket.Percent =
                    total == 0 ? 0 : Math.Round((decimal)bucket.Count * 100 / total, 2);
            }

            return buckets;
        }

        private static EmployeeDashboardListItem ToEmployeeDashboardListItem(EmployeeModel employee)
        {
            return new EmployeeDashboardListItem
            {
                EmployeeId = employee.Id,
                EmployeeCode = employee.EmployeeCode ?? "-",
                EmployeeName = employee.FullName,
                Subtitle = employee.Department?.DepartmentName ?? "Unassigned",
                Meta = employee.JoiningDate.ToString("dd-MMM-yyyy"),
                Badge = employee.IsActive ? "Active" : "Inactive",
            };
        }

        private static bool IsBlankAcademicRow(EmployeeAcademicInputViewModel academic)
        {
            bool hasDocument =
                academic.Documents != null
                && academic.Documents.Any(x => x != null && x.Length > 0);

            return string.IsNullOrWhiteSpace(academic.QualificationLevel)
                && string.IsNullOrWhiteSpace(academic.CourseName)
                && string.IsNullOrWhiteSpace(academic.Specialization)
                && string.IsNullOrWhiteSpace(academic.InstituteName)
                && string.IsNullOrWhiteSpace(academic.BoardOrUniversity)
                && !academic.PassingYear.HasValue
                && string.IsNullOrWhiteSpace(academic.ResultType)
                && !academic.Score.HasValue
                && string.IsNullOrWhiteSpace(academic.Grade)
                && !academic.IsHighestQualification
                && !hasDocument;
        }

        private static bool IsBlankPreviousEmploymentRow(
            EmployeePreviousEmploymentInputViewModel employment
        )
        {
            return string.IsNullOrWhiteSpace(employment.CompanyName)
                && string.IsNullOrWhiteSpace(employment.Designation)
                && string.IsNullOrWhiteSpace(employment.Department)
                && string.IsNullOrWhiteSpace(employment.EmploymentType)
                && !employment.StartDate.HasValue
                && !employment.EndDate.HasValue
                && !employment.LastSalary.HasValue
                && string.IsNullOrWhiteSpace(employment.ReasonForLeaving)
                && string.IsNullOrWhiteSpace(employment.CompanyAddress)
                && string.IsNullOrWhiteSpace(employment.CompanyCity)
                && string.IsNullOrWhiteSpace(employment.CompanyState)
                && string.IsNullOrWhiteSpace(employment.CompanyPinCode)
                && string.IsNullOrWhiteSpace(employment.CompanyWebsite)
                && string.IsNullOrWhiteSpace(employment.HRContactName)
                && string.IsNullOrWhiteSpace(employment.HRContactEmail)
                && string.IsNullOrWhiteSpace(employment.HRContactNumber)
                && (
                    employment.ExperienceLetters == null
                    || !employment.ExperienceLetters.Any(f => f != null && f.Length > 0)
                )
                && (
                    employment.RelievingLetters == null
                    || !employment.RelievingLetters.Any(f => f != null && f.Length > 0)
                );
        }

        private void ValidateAcademicDocuments(List<IFormFile>? files, string modelKey)
        {
            if (files == null || !files.Any())
            {
                return;
            }

            const long maximumFileSize = 5 * 1024 * 1024;

            var allowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".pdf",
                ".jpg",
                ".jpeg",
                ".png",
            };

            foreach (var file in files)
            {
                if (file == null || file.Length == 0)
                {
                    continue;
                }

                string extension = Path.GetExtension(file.FileName);

                if (!allowedExtensions.Contains(extension))
                {
                    ModelState.AddModelError(
                        modelKey,
                        "Academic documents must be PDF, JPG, JPEG or PNG files."
                    );

                    continue;
                }

                if (file.Length > maximumFileSize)
                {
                    ModelState.AddModelError(modelKey, "Academic document cannot exceed 5 MB.");

                    continue;
                }

                if (!HasValidFileSignature(file, extension))
                {
                    ModelState.AddModelError(
                        modelKey,
                        $"Academic document does not contain a valid {extension.ToUpperInvariant()} file."
                    );
                }
            }
        }

        #endregion Actions
    }
}
