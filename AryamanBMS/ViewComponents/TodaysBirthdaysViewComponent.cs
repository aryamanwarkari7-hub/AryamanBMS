using AryamanBMS.Controllers;
using AryamanBMS.Repositories.Interfaces;
using AryamanBMS.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.ViewComponents
{
    public class TodaysBirthdaysViewComponent : ViewComponent
    {
        private readonly IEmployeeRepository _employeeRepository;

        public TodaysBirthdaysViewComponent(IEmployeeRepository employeeRepository)
        {
            _employeeRepository = employeeRepository;
        }

        public async Task<IViewComponentResult> InvokeAsync()
        {
            var today = DateTime.Today;

            var employees = await _employeeRepository
                .Employees.AsNoTracking()
                .Include(x => x.Department)
                .Include(x => x.ApplicationUser)
                .Where(x =>
                    x.IsActive
                    && x.DateOfBirth.HasValue
                    && x.DateOfBirth.Value.Month == today.Month
                    && x.DateOfBirth.Value.Day == today.Day
                )
                .OrderBy(x => x.FirstName)
                .ThenBy(x => x.LastName)
                .ToListAsync();

            var items = employees
                .Select(x =>
                {
                    var name = x.FullName ?? "Employee";
                    var mobile = string.IsNullOrWhiteSpace(x.MobileNumber)
                        ? x.ApplicationUser?.PhoneNumber
                        : x.MobileNumber;

                    return new BirthdayListItemViewModel
                    {
                        EmployeeId = x.Id,
                        EmployeeCode = x.EmployeeCode ?? string.Empty,
                        EmployeeName = name,
                        DepartmentName = x.Department?.DepartmentName,
                        Day = today.Day,
                        Month = today.Month,
                        IsToday = true,
                        DaysUntil = 0,
                        WhatsAppUrl = BirthdayController.BuildWhatsAppBirthdayUrl(mobile, name),
                    };
                })
                .ToList();

            return View(items);
        }
    }
}
