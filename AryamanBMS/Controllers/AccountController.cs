using AryamanBMS.Business.Interfaces;
using AryamanBMS.Data;
using AryamanBMS.Models;
using AryamanBMS.Repositories.Interfaces;
using AryamanBMS.Services.Interfaces;
using AryamanBMS.ViewModels;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Controllers
{
    [Authorize]
    public class AccountController : Controller
    {
        private readonly SignInManager<ApplicationUserModel> _signInManager;
        private readonly UserManager<ApplicationUserModel> _userManager;
        private readonly IEmployeeRepository _employeeRepository;
        private readonly IAttendanceRepository _attendanceRepository;
        private readonly IWebHostEnvironment _webHostEnvironment;
        private readonly INotificationService _notificationService;
        private readonly ILogger<AccountController> _logger;
        private readonly ILoginHistoryService _loginHistoryService;

        private const string DeviceIdCookieName = "AryamanBMS.DeviceId";

        private const int DeviceIdCookieDays = 365;
        private readonly IPasswordChangeLogService _passwordChangeLogService;
        private readonly ApplicationDbContext _context;
        private readonly IDailyWorkReportRepository _dailyWorkReportRepository;

        public AccountController(
            SignInManager<ApplicationUserModel> signInManager,
            UserManager<ApplicationUserModel> userManager,
            IEmployeeRepository employeeRepository,
            IAttendanceRepository attendanceRepository,
            IWebHostEnvironment webHostEnvironment,
            INotificationService notificationService,
            ILogger<AccountController> logger,
            ILoginHistoryService loginHistoryService,
            IPasswordChangeLogService passwordChangeLogService,
            ApplicationDbContext context,
            IDailyWorkReportRepository dailyWorkReportRepository
        )
        {
            _signInManager = signInManager;
            _userManager = userManager;
            _employeeRepository = employeeRepository;
            _attendanceRepository = attendanceRepository;
            _webHostEnvironment = webHostEnvironment;
            _notificationService = notificationService;
            _logger = logger;
            _loginHistoryService = loginHistoryService;
            _passwordChangeLogService = passwordChangeLogService;
            _context = context;
            _dailyWorkReportRepository = dailyWorkReportRepository;
        }

        // ==========================================
        // SIGN IN WORKFLOWS
        // ==========================================

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> Login()
        {
            if (User.Identity != null && User.Identity.IsAuthenticated)
            {
                var user = await _userManager.GetUserAsync(User);

                if (user != null)
                {
                    var employee = await _employeeRepository
                        .Employees.AsNoTracking()
                        .FirstOrDefaultAsync(e => e.ApplicationUserId == user.Id);

                    if (!user.IsActive || (employee != null && !employee.IsActive))
                    {
                        await _signInManager.SignOutAsync();
                        return View();
                    }

                    return await RedirectByRoleAsync(user);
                }

                await _signInManager.SignOutAsync();
            }

            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowAnonymous]
        public async Task<IActionResult> Login(LoginViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            string attemptedUserName = model.UserName?.Trim() ?? string.Empty;

            var user = await _userManager.FindByNameAsync(attemptedUserName);

            if (user == null)
            {
                await RecordLoginHistorySafeAsync(
                    attemptedUserName: attemptedUserName,
                    eventType: "UnknownUser",
                    isSuccessful: false,
                    failureReason: "No user account matched the supplied username."
                );

                ModelState.AddModelError("", "Invalid username or password.");

                return View(model);
            }

            // 1. Check User Account Active Status
            if (!user.IsActive)
            {
                await RecordLoginHistorySafeAsync(
                    attemptedUserName: attemptedUserName,
                    eventType: "InactiveAccount",
                    isSuccessful: false,
                    userId: user.Id,
                    failureReason: "Login attempted using an inactive user account."
                );

                ModelState.AddModelError(
                    "",
                    "Your account is inactive. Please contact the administrator."
                );
                return View(model);
            }

            // 2. Check Linked Employee Profile Active Status
            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(e => e.ApplicationUserId == user.Id);

            if (
                employee != null
                && (
                    !employee.IsActive
                    || (
                        employee.LastWorkingDate.HasValue
                        && employee.LastWorkingDate.Value.Date < DateTime.Today
                    )
                )
            )
            {
                await RecordLoginHistorySafeAsync(
                    attemptedUserName: attemptedUserName,
                    eventType: "InactiveEmployee",
                    isSuccessful: false,
                    userId: user.Id,
                    failureReason: "Login attempted by a deactivated or relieved employee."
                );

                ModelState.AddModelError(
                    "",
                    "Your employee profile has been deactivated. Please contact HR or the administrator."
                );
                return View(model);
            }

            var result = await _signInManager.CheckPasswordSignInAsync(
                user,
                model.Password,
                lockoutOnFailure: true
            );

            if (result.Succeeded)
            {
                // This invalidates every previously issued login cookie
                // for this user account.
                await _userManager.UpdateSecurityStampAsync(user);

                await _signInManager.SignInAsync(user, isPersistent: model.RememberMe);
            }

            if (result.Succeeded)
            {
                bool alreadyLoggedToday = await _loginHistoryService.HasSuccessfulLoginTodayAsync(
                    user.Id
                );

                if (!alreadyLoggedToday)
                {
                    await RecordLoginHistorySafeAsync(
                        attemptedUserName: user.UserName ?? attemptedUserName,
                        eventType: "Login",
                        isSuccessful: true,
                        userId: user.Id
                    );

                    await NotifyAdminsOfLoginAsync(user);
                }

                await SetActivityStatusAsync(user, "Available", message: null, isManual: false);

                await PrepareBirthdayCelebrationAsync(user);
                await PrepareUpcomingHolidayPopupAsync(user);
                await PrepareAdminHolidayConfirmationAsync(user);
                await SetEmployeeLoginWelcomeMessageAsync(user);

                return await RedirectByRoleAsync(user);
            }

            if (result.IsLockedOut)
            {
                await RecordLoginHistorySafeAsync(
                    attemptedUserName: attemptedUserName,
                    eventType: "AccountLocked",
                    isSuccessful: false,
                    userId: user.Id,
                    failureReason: "Account locked after repeated failed login attempts."
                );

                ModelState.AddModelError(
                    "",
                    "This account has been temporarily locked due to multiple failed entry attempts. Please wait 15 minutes."
                );

                return View(model);
            }

            await RecordLoginHistorySafeAsync(
                attemptedUserName: attemptedUserName,
                eventType: "InvalidPassword",
                isSuccessful: false,
                userId: user.Id,
                failureReason: "Invalid password supplied."
            );

            ModelState.AddModelError("", "Invalid username or password.");

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            var user = await _userManager.GetUserAsync(User);

            if (user != null)
            {
                // Check if user is linked to an active employee profile
                var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(e =>
                    e.ApplicationUserId == user.Id && e.IsActive
                );

                if (employee != null)
                {
                    // Check if employee checked in today
                    var todayAttendance =
                        await _attendanceRepository.Attendances.FirstOrDefaultAsync(a =>
                            a.EmployeeId == employee.Id && a.AttendanceDate.Date == DateTime.Today
                        );

                    if (todayAttendance != null && todayAttendance.CheckInTime != null)
                    {
                        bool hasSubmittedDwr = await _dailyWorkReportRepository.ExistsForDateAsync(
                            employee.Id,
                            DateTime.Today
                        );

                        if (!hasSubmittedDwr)
                        {
                            TempData["Error"] =
                                "You cannot log out until you submit your Daily Work Report for today.";
                            return RedirectToAction(
                                "Index",
                                "DailyWorkReport",
                                new { mine = true }
                            );
                        }
                    }
                }

                await SetActivityStatusAsync(user, "Offline");
            }

            await _signInManager.SignOutAsync();

            return RedirectToAction(nameof(Login));
        }

        [AllowAnonymous]
        public IActionResult AccessDenied()
        {
            return View();
        }

        // ==========================================
        // PASSWORD RECOVERY WORKFLOWS
        // ==========================================

        [HttpGet]
        [AllowAnonymous]
        public IActionResult ForgotPassword()
        {
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowAnonymous]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            // 1. Locate the employee account within your system registry
            var user = await _userManager.FindByEmailAsync(model.Email);

            // Security Check: Guarding against unauthorized access or inactive employee profiles
            if (user == null || !user.IsActive)
            {
                TempData["SuccessMessage"] =
                    "If an active workspace profile is linked, verification tracking instructions have been generated.";
                return RedirectToAction(nameof(ForgotPassword));
            }

            // 2. Generate the single-use cryptographic security token via Identity Manager
            var token = await _userManager.GeneratePasswordResetTokenAsync(user);

            // 3. Associate it directly with your custom ResetPassword action
            // This perfectly binds to your ResetPasswordViewModel properties when the link is clicked
            var callbackUrl = Url.Action(
                "ResetPassword",
                "Account",
                new { userId = user.Id, token = token },
                protocol: Request.Scheme
            );

            if (_webHostEnvironment.IsDevelopment())
            {
                _logger.LogInformation(
                    "ARYAMAN BMS development reset link generated: {ResetLink}",
                    callbackUrl
                );

                TempData["DebugResetLink"] = callbackUrl;
            }

            TempData["SuccessMessage"] =
                "If an active workspace profile is linked, verification tracking instructions have been generated.";
            return RedirectToAction(nameof(ForgotPassword));
        }

        // ==========================================
        // REVENUE CONTROL LOGGED PROFILES
        // ==========================================

        [HttpGet]
        public async Task<IActionResult> Profile()
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction("Login");
            }

            var roles = await _userManager.GetRolesAsync(user);

            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .Include(x => x.Department)
                .Include(x => x.Designation)
                .FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);

            string displayName = employee?.FullName ?? user.FullName ?? user.UserName ?? "User";

            var model = new AccountProfileViewModel
            {
                User = user,
                Employee = employee,
                RoleName = roles.FirstOrDefault() ?? "-",
                Initials = BuildInitials(displayName),
            };

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UploadProfilePhoto(
            IFormFile? profilePhoto,
            string? croppedProfilePhoto
        )
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction(nameof(Login));
            }

            if (!string.IsNullOrWhiteSpace(croppedProfilePhoto))
            {
                var commaIndex = croppedProfilePhoto.IndexOf(',');
                string? declaredContentType = null;

                if (commaIndex >= 0)
                {
                    string metadata = croppedProfilePhoto[..commaIndex];

                    if (metadata.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        int separatorIndex = metadata.IndexOf(';');

                        if (separatorIndex > 5)
                        {
                            declaredContentType = metadata[5..separatorIndex];
                        }
                    }

                    croppedProfilePhoto = croppedProfilePhoto[(commaIndex + 1)..];
                }

                byte[] bytes;

                try
                {
                    bytes = Convert.FromBase64String(croppedProfilePhoto);
                }
                catch (FormatException)
                {
                    TempData["Error"] = "Profile photo data is invalid.";

                    return RedirectToAction(nameof(Profile));
                }

                const long croppedMaxBytes = 2 * 1024 * 1024;

                if (bytes.Length > croppedMaxBytes)
                {
                    TempData["Error"] = "Profile photo must be 2 MB or smaller.";
                    return RedirectToAction(nameof(Profile));
                }

                if (
                    !TryGetAllowedImageType(
                        bytes,
                        out string croppedExtension,
                        out string croppedContentType
                    )
                    || (
                        !string.IsNullOrWhiteSpace(declaredContentType)
                        && !string.Equals(
                            declaredContentType,
                            croppedContentType,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                )
                {
                    TempData["Error"] = "Only valid JPG, PNG or WEBP profile photos are allowed.";

                    return RedirectToAction(nameof(Profile));
                }

                string croppedFolderPath = Path.Combine(
                    _webHostEnvironment.WebRootPath,
                    "uploads",
                    "profile-photos"
                );

                Directory.CreateDirectory(croppedFolderPath);

                string croppedFileName = $"{user.Id}{croppedExtension}";
                string croppedFullPath = Path.Combine(croppedFolderPath, croppedFileName);

                DeleteExistingProfilePhotoFiles(croppedFolderPath, user.Id);

                await System.IO.File.WriteAllBytesAsync(croppedFullPath, bytes);

                user.ProfilePhotoPath = BuildProfilePhotoUrl(croppedFileName);

                var croppedResult = await _userManager.UpdateAsync(user);

                if (!croppedResult.Succeeded)
                {
                    TempData["Error"] = "Profile photo could not be updated.";
                    return RedirectToAction(nameof(Profile));
                }

                TempData["Success"] = "Profile photo updated successfully.";
                return RedirectToAction(nameof(Profile));
            }

            if (profilePhoto == null || profilePhoto.Length == 0)
            {
                TempData["Error"] = "Please select a profile photo.";
                return RedirectToAction(nameof(Profile));
            }

            const long maxBytes = 2 * 1024 * 1024;

            if (profilePhoto.Length > maxBytes)
            {
                TempData["Error"] = "Profile photo must be 2 MB or smaller.";
                return RedirectToAction(nameof(Profile));
            }

            string extension = Path.GetExtension(profilePhoto.FileName).ToLowerInvariant();

            string[] allowedExtensions = { ".jpg", ".jpeg", ".png", ".webp" };

            if (!allowedExtensions.Contains(extension))
            {
                TempData["Error"] = "Only JPG, PNG or WEBP profile photos are allowed.";
                return RedirectToAction(nameof(Profile));
            }

            byte[] uploadedBytes;

            await using (var memoryStream = new MemoryStream())
            {
                await profilePhoto.CopyToAsync(memoryStream);
                uploadedBytes = memoryStream.ToArray();
            }

            if (!TryGetAllowedImageType(uploadedBytes, out string detectedExtension, out _))
            {
                TempData["Error"] = "Uploaded profile photo content is not valid.";

                return RedirectToAction(nameof(Profile));
            }

            string folderPath = Path.Combine(
                _webHostEnvironment.WebRootPath,
                "uploads",
                "profile-photos"
            );

            Directory.CreateDirectory(folderPath);

            string fileName = $"{user.Id}{detectedExtension}";

            string fullPath = Path.Combine(folderPath, fileName);

            DeleteExistingProfilePhotoFiles(folderPath, user.Id);

            await System.IO.File.WriteAllBytesAsync(fullPath, uploadedBytes);

            user.ProfilePhotoPath = BuildProfilePhotoUrl(fileName);

            var result = await _userManager.UpdateAsync(user);

            if (!result.Succeeded)
            {
                TempData["Error"] = "Profile photo could not be updated.";
                return RedirectToAction(nameof(Profile));
            }

            TempData["Success"] = "Profile photo updated successfully.";
            return RedirectToAction(nameof(Profile));
        }

        private static bool TryGetAllowedImageType(
            byte[] bytes,
            out string extension,
            out string contentType
        )
        {
            extension = string.Empty;
            contentType = string.Empty;

            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            {
                extension = ".jpg";
                contentType = "image/jpeg";
                return true;
            }

            if (
                bytes.Length >= 8
                && bytes[0] == 0x89
                && bytes[1] == 0x50
                && bytes[2] == 0x4E
                && bytes[3] == 0x47
                && bytes[4] == 0x0D
                && bytes[5] == 0x0A
                && bytes[6] == 0x1A
                && bytes[7] == 0x0A
            )
            {
                extension = ".png";
                contentType = "image/png";
                return true;
            }

            if (
                bytes.Length >= 12
                && bytes[0] == 0x52
                && bytes[1] == 0x49
                && bytes[2] == 0x46
                && bytes[3] == 0x46
                && bytes[8] == 0x57
                && bytes[9] == 0x45
                && bytes[10] == 0x42
                && bytes[11] == 0x50
            )
            {
                extension = ".webp";
                contentType = "image/webp";
                return true;
            }

            return false;
        }

        private static string BuildProfilePhotoUrl(string fileName)
        {
            return $"/uploads/profile-photos/{fileName}?v={DateTime.UtcNow.Ticks}";
        }

        private static void DeleteExistingProfilePhotoFiles(string folderPath, string userId)
        {
            foreach (string extension in new[] { ".jpg", ".jpeg", ".png", ".webp" })
            {
                string existingPath = Path.Combine(folderPath, $"{userId}{extension}");

                if (System.IO.File.Exists(existingPath))
                {
                    System.IO.File.Delete(existingPath);
                }
            }
        }

        private static string BuildInitials(string name)
        {
            return string.Join(
                    "",
                    name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(x => x[0])
                )
                .ToUpperInvariant();
        }

        [HttpGet]
        public IActionResult ChangePassword()
        {
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction(nameof(Login));
            }

            var result = await _userManager.ChangePasswordAsync(
                user!,
                model.CurrentPassword,
                model.NewPassword
            );

            if (result.Succeeded)
            {
                await LogPasswordChangeAsync(user, user, "SelfChange");

                var admins = await _userManager.GetUsersInRoleAsync("Admin");
                var hrUsers = await _userManager.GetUsersInRoleAsync("HR");

                var recipients = admins
                    .Concat(hrUsers)
                    .Where(x => x.IsActive)
                    .GroupBy(x => x.Id)
                    .Select(x => x.First());

                foreach (var recipient in recipients)
                {
                    // Don't notify the user who changed their own password.
                    if (recipient.Id == user.Id)
                    {
                        continue;
                    }

                    await _notificationService.CreateAsync(
                        recipient.Id,
                        "Password Changed",
                        $"{user.FullName ?? user.UserName} changed their account password.",
                        "Security",
                        "PasswordChangeLog",
                        null,
                        Url.Action("Index", "PasswordChangeLog")
                    );
                }

                TempData["Success"] = "Password changed successfully.";

                return RedirectToAction("Profile");
            }

            foreach (var error in result.Errors)
            {
                ModelState.AddModelError("", error.Description);
            }

            return View(model);
        }

        // ==========================================
        // HANDSHAKE VERIFICATION & PASSWORD RESET
        // ==========================================

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> ResetPassword(string userId, string token)
        {
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(token))
            {
                ModelState.AddModelError("", "Invalid or expired security validation credentials.");
                return RedirectToAction(nameof(Login));
            }

            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
            {
                return RedirectToAction(nameof(Login));
            }

            // Populate your existing model properties along with the security token
            var model = new ResetPasswordViewModel
            {
                UserId = userId,
                Token = token,
                UserName = user.UserName ?? string.Empty,
            };

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowAnonymous]
        public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            // 1. Retrieve the target user using the hidden UserId field
            var user = await _userManager.FindByIdAsync(model.UserId);
            if (user == null)
            {
                // Security best practice: Redirect to login with a vague success message
                // to avoid disclosing user presence to enumeration bots.
                TempData["Success"] = "Your system security credentials have been updated.";
                return RedirectToAction(nameof(Login));
            }

            // 2. Perform the secure reset using the single-use token and the new password
            var result = await _userManager.ResetPasswordAsync(
                user,
                model.Token,
                model.NewPassword
            );

            if (result.Succeeded)
            {
                // Clear any lockout restrictions caused by previous failed logins.
                await _userManager.ResetAccessFailedCountAsync(user);

                // Record the password reset event.
                await LogPasswordChangeAsync(user, null, "PasswordReset");

                TempData["Success"] =
                    "Your password has been successfully reset. Please log in with your new credentials.";

                return RedirectToAction(nameof(Login));
            }

            // 4. If Identity password policies fail (e.g., password too short), append errors to UI
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError("", error.Description);
            }

            return View(model);
        }

        #region Helpers

        private async Task<IActionResult> RedirectByRoleAsync(ApplicationUserModel user)
        {
            var roles = await _userManager.GetRolesAsync(user);

            if (
                !roles.Contains("Admin")
                && (roles.Contains("Employee") || roles.Contains("HR") || roles.Contains("Master"))
            )
            {
                var employee = await _employeeRepository
                    .Employees.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);

                if (employee == null)
                {
                    return RedirectToAction("Index", "Attendance");
                }

                bool attendanceMarked = await _attendanceRepository
                    .Attendances.AsNoTracking()
                    .AnyAsync(x =>
                        x.EmployeeId == employee.Id && x.AttendanceDate.Date == DateTime.Today
                    );

                if (!attendanceMarked)
                {
                    return RedirectToAction("Index", "Attendance");
                }

                return RedirectToAction("MyDashboard", "Employee");
            }

            return RedirectToAction("Index", "Dashboard");
        }

        private async Task SetEmployeeLoginWelcomeMessageAsync(ApplicationUserModel user)
        {
            var roles = await _userManager.GetRolesAsync(user);

            if (
                !roles.Contains("Employee")
                || roles.Contains("Admin")
                || roles.Contains("HR")
                || roles.Contains("Master")
            )
            {
                return;
            }

            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);

            string displayName = employee?.FullName ?? user.FullName ?? user.UserName ?? "Employee";

            TempData["EmployeeWelcomeName"] = displayName;
            TempData["EmployeeWelcomeMessage"] = "Welcome back to your workspace.";

            if (!string.IsNullOrWhiteSpace(user.ProfilePhotoPath))
            {
                TempData["EmployeeWelcomePhoto"] = user.ProfilePhotoPath;
            }
        }

        private async Task PrepareUpcomingHolidayPopupAsync(ApplicationUserModel loggedInUser)
        {
            var holidayRepo = HttpContext.RequestServices.GetService<IHolidayRepository>();
            if (holidayRepo == null)
                return;

            var tomorrow = DateTime.Today.AddDays(1);
            // Only show celebration popup if the holiday has been confirmed!
            var holidays = await holidayRepo.GetActiveConfirmedInRangeAsync(tomorrow, tomorrow);
            var holiday = holidays.FirstOrDefault();

            if (holiday == null)
                return;

            TempData["HolidayPopupName"] = holiday.HolidayName;
            TempData["HolidayPopupDate"] = tomorrow.ToString("dddd, dd MMMM yyyy");
            TempData["HolidayPopupDay"] = tomorrow.ToString("dddd");
            TempData["HolidayPopupType"] = string.IsNullOrWhiteSpace(holiday.HolidayType)
                ? "Office Holiday"
                : holiday.HolidayType;
        }

        private async Task PrepareAdminHolidayConfirmationAsync(ApplicationUserModel loggedInUser)
        {
            var roles = await _userManager.GetRolesAsync(loggedInUser);
            if (
                !roles.Any(r =>
                    r.Equals("Admin", StringComparison.OrdinalIgnoreCase)
                    || r.Equals("HR", StringComparison.OrdinalIgnoreCase)
                    || r.Equals("Master", StringComparison.OrdinalIgnoreCase)
                )
            )
            {
                return;
            }

            var holidayRepo = HttpContext.RequestServices.GetService<IHolidayRepository>();
            if (holidayRepo == null)
                return;

            // Check if any unconfirmed holiday falls within the next 2 days
            var unconfirmedHolidays = await holidayRepo.GetUpcomingUnconfirmedHolidaysAsync(2);
            var target = unconfirmedHolidays.FirstOrDefault();

            if (target == null)
                return;

            TempData["AdminHolidayConfirmId"] = target.HolidayId;
            TempData["AdminHolidayConfirmName"] = target.HolidayName;
            TempData["AdminHolidayConfirmDate"] = target.HolidayDate.ToString("yyyy-MM-dd");
            TempData["AdminHolidayConfirmDisplayDate"] = target.HolidayDate.ToString(
                "dddd, dd-MMM-yyyy"
            );
            TempData["AdminHolidayConfirmDay"] = target.DayName;
            TempData["AdminHolidayConfirmType"] = target.HolidayType;
        }

        private static readonly HashSet<string> AllowedActivityStatuses = new(
            StringComparer.OrdinalIgnoreCase
        )
        {
            "Available",
            "Busy",
            "Away",
            "Do Not Disturb",
            "Offline",
        };

        private async Task SetActivityStatusAsync(
            ApplicationUserModel user,
            string status,
            string? message = null,
            bool isManual = false
        )
        {
            if (!AllowedActivityStatuses.Contains(status))
            {
                status = "Available";
                isManual = false;
            }

            bool allowsStatusMessage =
                status.Equals("Busy", StringComparison.OrdinalIgnoreCase)
                || status.Equals("Do Not Disturb", StringComparison.OrdinalIgnoreCase);

            var now = DateTime.Now;

            user.ActivityStatus = status;

            user.ActivityStatusMessage =
                allowsStatusMessage && !string.IsNullOrWhiteSpace(message) ? message.Trim() : null;

            user.ActivityStatusUpdatedOn = now;
            user.LastSeenOn = now;
            user.IsActivityStatusManual = isManual;

            await _userManager.UpdateAsync(user);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateActivityStatus(
            string activityStatus,
            string? activityStatusMessage,
            string? returnUrl = null
        )
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction(nameof(Login));
            }

            if (!AllowedActivityStatuses.Contains(activityStatus))
            {
                TempData["Error"] = "Invalid activity status.";
                return RedirectToAction(nameof(Profile));
            }

            bool isManual =
                activityStatus.Equals("Busy", StringComparison.OrdinalIgnoreCase)
                || activityStatus.Equals("Do Not Disturb", StringComparison.OrdinalIgnoreCase);

            await SetActivityStatusAsync(user, activityStatus, activityStatusMessage, isManual);

            TempData["Success"] = "Activity status updated.";

            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return LocalRedirect(returnUrl);
            }

            return RedirectToAction(nameof(Profile));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ActivityHeartbeat(bool isActive)
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return Unauthorized();
            }

            var now = DateTime.Now;

            user.LastSeenOn = now;

            if (
                !user.IsActivityStatusManual
                && !string.Equals(
                    user.ActivityStatus,
                    "Offline",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                string requiredStatus = isActive ? "Available" : "Away";

                if (
                    !string.Equals(
                        user.ActivityStatus,
                        requiredStatus,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    user.ActivityStatus = requiredStatus;
                    user.ActivityStatusMessage = null;
                    user.ActivityStatusUpdatedOn = now;
                }
            }

            var result = await _userManager.UpdateAsync(user);

            if (!result.Succeeded)
            {
                return StatusCode(
                    StatusCodes.Status500InternalServerError,
                    new { message = "Activity status could not be updated." }
                );
            }

            return Ok(
                new
                {
                    status = user.ActivityStatus,
                    lastSeenOn = user.LastSeenOn,
                    isManual = user.IsActivityStatusManual,
                }
            );
        }

        private async Task NotifyAdminsOfLoginAsync(ApplicationUserModel loggedInUser)
        {
            try
            {
                var admins = await _userManager.GetUsersInRoleAsync("Admin");

                string displayName = !string.IsNullOrWhiteSpace(loggedInUser.FullName)
                    ? loggedInUser.FullName
                    : loggedInUser.UserName ?? "User";

                string ipAddress =
                    HttpContext.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "Unknown IP";

                string loginTime = DateTime.Now.ToString("dd MMM yyyy, hh:mm tt");

                foreach (var admin in admins)
                {
                    if (!admin.IsActive)
                    {
                        continue;
                    }

                    // Do not notify an Admin about their own login.
                    if (admin.Id == loggedInUser.Id)
                    {
                        continue;
                    }

                    await _notificationService.CreateAsync(
                        userId: admin.Id,
                        title: "User Logged In",
                        message: $"{displayName} logged in on " + $"{loginTime} from {ipAddress}.",
                        notificationType: "Login",
                        referenceType: "ApplicationUser",
                        referenceId: null,
                        actionUrl: "/User/Index"
                    );
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Admin login notification failed for user {UserId}.",
                    loggedInUser.Id
                );
            }
        }

        private async Task PrepareBirthdayCelebrationAsync(ApplicationUserModel loggedInUser)
        {
            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(x =>
                    x.ApplicationUserId == loggedInUser.Id && x.IsActive && x.DateOfBirth.HasValue
                );

            if (
                employee?.DateOfBirth == null
                || !IsBirthdayToday(employee.DateOfBirth.Value, DateTime.Today)
            )
            {
                return;
            }

            TempData["BirthdayCelebrationName"] = employee.FullName;

            TempData["BirthdayCelebrationMessage"] =
                $"Happy birthday, {employee.FullName}. Wishing you a wonderful day and a fantastic year ahead.";
        }

        private static bool IsBirthdayToday(DateTime dateOfBirth, DateTime today)
        {
            if (dateOfBirth.Month == 2 && dateOfBirth.Day == 29 && !DateTime.IsLeapYear(today.Year))
            {
                return today.Month == 2 && today.Day == 28;
            }

            return dateOfBirth.Month == today.Month && dateOfBirth.Day == today.Day;
        }

        private string GetOrCreateDeviceId()
        {
            if (
                Request.Cookies.TryGetValue(DeviceIdCookieName, out string? existingDeviceId)
                && !string.IsNullOrWhiteSpace(existingDeviceId)
            )
            {
                return existingDeviceId;
            }

            string deviceId = $"DEV-{Guid.NewGuid():N}";

            Response.Cookies.Append(
                DeviceIdCookieName,
                deviceId,
                new CookieOptions
                {
                    HttpOnly = true,
                    Secure = Request.IsHttps,
                    SameSite = SameSiteMode.Lax,
                    Expires = DateTimeOffset.UtcNow.AddDays(DeviceIdCookieDays),
                    IsEssential = true,
                }
            );

            return deviceId;
        }

        private async Task RecordLoginHistorySafeAsync(
            string attemptedUserName,
            string eventType,
            bool isSuccessful,
            string? userId = null,
            string? failureReason = null
        )
        {
            try
            {
                string ipAddress =
                    HttpContext.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "Unknown";

                string userAgent = Request.Headers.UserAgent.ToString();

                string deviceId = GetOrCreateDeviceId();

                if (userAgent.Length > 500)
                {
                    userAgent = userAgent[..500];
                }

                await _loginHistoryService.RecordAsync(
                    attemptedUserName: attemptedUserName,
                    eventType: eventType,
                    isSuccessful: isSuccessful,
                    userId: userId,
                    failureReason: failureReason,
                    ipAddress: ipAddress,
                    userAgent: userAgent,
                    deviceId: deviceId
                );
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Login history could not be recorded for {UserName}.",
                    attemptedUserName
                );
            }
        }

        private async Task LogPasswordChangeAsync(
            ApplicationUserModel targetUser,
            ApplicationUserModel? changedByUser,
            string changeType
        )
        {
            await _passwordChangeLogService.RecordAsync(
                userId: targetUser.Id,
                userName: targetUser.UserName,
                email: targetUser.Email,
                changedByUserId: changedByUser?.Id,
                changedByUserName: changedByUser?.UserName,
                changeType: changeType,
                ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString(),
                userAgent: Request.Headers.UserAgent.ToString()
            );
        }

        #endregion Helpers
    }
}
