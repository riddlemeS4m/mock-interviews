using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MockInterviews.Data.Access.Emails;
using MockInterviews.Data.Access.Reports;
using MockInterviews.Data.Constants;
using MockInterviews.Data.Contexts;
using MockInterviews.Email;
using MockInterviews.Interfaces.IServices;
using MockInterviews.Models.Entities;
using MockInterviews.Models.Identity;
using MockInterviews.Models.ViewModels.Shared;
using MockInterviews.Models.ViewModels.SignupInterviewerTimeslotsController;
using MockInterviews.Options;
using MockInterviews.Services;
using SendGrid.Helpers.Errors.Model;


namespace MockInterviews.Controllers
{
    public class SignupInterviewerTimeslotsController : Controller
    {
        private readonly MockInterviewsDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IEmailTransport _emailTransport;
        private readonly AccountInvitationService _accountInvitationService;
        private readonly ParticipantSchedulingService _participantSchedulingService;
        private readonly string _superUserEmail;

        public SignupInterviewerTimeslotsController(MockInterviewsDbContext context,
            UserManager<ApplicationUser> userManager,
            IEmailTransport emailTransport,
            IOptions<SuperUserOptions> superUserOptions,
            AccountInvitationService accountInvitationService,
            ParticipantSchedulingService participantSchedulingService)
        {
            _context = context;
            _userManager = userManager;
            _emailTransport = emailTransport;
            _accountInvitationService = accountInvitationService;
            _participantSchedulingService = participantSchedulingService;
            _superUserEmail = superUserOptions.Value.Email;
        }

        // GET: SignupInterviewerTimeslots
        [Authorize(Roles = RolesConstants.AdministrationRoles)]
        public async Task<IActionResult> Index()
        {
            var signupInterviewTimeslots = await _context.InterviewerTimeslots
                .Include(s => s.InterviewerSignup)
                .Include(s => s.Timeslot)
                .ThenInclude(s => s.Event)
                .OrderBy(ve => ve.InterviewerSignup.InterviewerId)
                .ThenBy(ve => ve.Timeslot.Event.Date)
                .ThenBy(ve => ve.Timeslot.Time)
                .Where(s => s.Timeslot.Event.IsActive)
                .ToListAsync();

            var timeRanges = new ControlBreakInterviewer(_userManager);
            var groupedEvents = await timeRanges.ToTimeRanges(signupInterviewTimeslots);

            return View(groupedEvents);
        }

        // GET: SignupInterviewerTimeslots
        [Authorize(Roles = RolesConstants.AdministrationRoles)]
        public async Task<IActionResult> LunchReport()
        {
            var uniqueSignupInterviewerTimeslots = await _context.InterviewerTimeslots
                .Include(s => s.InterviewerSignup)
                .Include(s => s.Timeslot)
                .ThenInclude(s => s.Event)
                .Where(s => s.Timeslot.Event.For221 == For221.n &&
                    s.Timeslot.Event.IsActive)
                .ToListAsync();

            var groupedSignupInterviewerTimeslots = uniqueSignupInterviewerTimeslots
                .GroupBy(s => new { s.InterviewerSignup.InterviewerId, s.Timeslot.EventId })
                .Select(g => g.First()) // Select the first element from each group (unique combination)
                .OrderBy(ve => ve.InterviewerSignup.InterviewerId)
                .ThenBy(ve => ve.TimeslotId)
                .ToList();

            var lunchReports = groupedSignupInterviewerTimeslots.Select(timeslot => new LunchReport
            {
                Name = timeslot.InterviewerSignup.FirstName + " " + timeslot.InterviewerSignup.LastName,
                LunchDesire = timeslot.InterviewerSignup.Lunch ?? false,
                ForDate = timeslot.Timeslot.Event.Date
            }).ToList();
            var lunchTotals = groupedSignupInterviewerTimeslots
                .GroupBy(timeslot => timeslot.Timeslot.EventId)
                .Select(group => new LunchTotalViewModel(
                    group.First().Timeslot.Event.Name,
                    group.First().Timeslot.Event.Date,
                    group.Count(timeslot => timeslot.InterviewerSignup.Lunch == true)))
                .OrderBy(total => total.Date)
                .ToList();
            var lunchReport = new LunchReportViewModel
            {
                LunchReports = lunchReports,
                LunchTotals = lunchTotals
            };

            return View("LunchReport", lunchReport);
        }

        // GET: SignupInterviewerTimeslots/Details/5
        [Authorize(Roles = RolesConstants.AdministrationRoles)]
        public async Task<IActionResult> Details(int? id)
        {
            if (id == null || _context.InterviewerTimeslots == null)
            {
                return NotFound();
            }

            var signupInterviewerTimeslot = await _context.InterviewerTimeslots
                .Include(s => s.InterviewerSignup)
                .Include(s => s.Timeslot)
                .ThenInclude(s => s.Event)
                .FirstOrDefaultAsync(m => m.Id == id);
            if (signupInterviewerTimeslot == null)
            {
                return NotFound();
            }

            return View(signupInterviewerTimeslot);
        }

        // GET: SignupInterviewerTimeslots/Create
        //[Authorize(Roles = RolesConstants.InterviewerRole)]
        [AllowAnonymous]
        public async Task<IActionResult> Create()
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

            var company = "";
            var email = "";
            var firstName = "";
            var lastName = "";

            var timeslots = new List<Timeslot>();

            if (string.IsNullOrEmpty(userId))
            {
                var eligibleStartTimeslots = await _context.Timeslots
                    .Where(x => x.IsInterviewer && x.IsActive)
                    .Include(y => y.Event)
                    .Where(x => x.Event.IsActive && x.Event.For221 != For221.y)
                    .ToListAsync();
                timeslots = (await _participantSchedulingService.ComposeEligibleInterviewerTimeslotsAsync(
                    eligibleStartTimeslots)).ToList();
            }
            else
            {
                var theirClass = GetClass(User.IsInRole(RolesConstants.StudentRole));
                var eligibleStartTimeslots = await _context.Timeslots
                    .Where(x => x.IsInterviewer && x.IsActive)
                    .Include(y => y.Event)
                    .Where(x => x.Event.IsActive &&
                        x.Event.For221 != theirClass)
                    .ToListAsync();
                var existingTimeslotIds = await _context.InterviewerTimeslots
                    .Where(x => x.InterviewerSignup.InterviewerId == userId)
                    .Select(x => x.TimeslotId)
                    .ToListAsync();
                timeslots = (await _participantSchedulingService.ComposeEligibleInterviewerTimeslotsAsync(
                        eligibleStartTimeslots))
                    .Where(timeslot => !existingTimeslotIds.Contains(timeslot.Id))
                    .ToList();

                var user = await _userManager.FindByIdAsync(userId);
                company = user?.Company ?? string.Empty;
                email = user?.Email ?? string.Empty;
                firstName = user?.FirstName ?? string.Empty;
                lastName = user?.LastName ?? string.Empty;
            }

            var dates = await _context.Events
                    .Where(x => x.IsActive)
                    .ToListAsync();



            SignupInterviewerTimeslotsViewModel volunteerEventsViewModel = new()
            {
                Timeslots = timeslots,
                EventDays = _participantSchedulingService.ComposeEventDays(timeslots),
                SignupInterviewer = new InterviewerSignup
                {
                    IsBehavioral = false,
                    IsTechnical = false,
                    IsCase = false,
                    IsVirtual = false,
                    InPerson = false
                },
                EventDates = dates,
                Company = company,
                Email = email,
                FirstName = firstName,
                LastName = lastName
            };

            if (timeslots.Count == 0)
            {
                volunteerEventsViewModel.SignedUp = true;
            }
            else
            {
                volunteerEventsViewModel.SignedUp = false;
            }

            return View(volunteerEventsViewModel);
        }

        // POST: SignupInterviewerTimeslots/Create
        // To protect from overposting attacks, enable the specific properties you want to bind to.
        // For more details, see http://go.microsoft.com/fwlink/?LinkId=317598.
        //[Authorize(Roles = RolesConstants.InterviewerRole)]
        [AllowAnonymous]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(int[] SelectedTimeslotIds,
            [Bind("IsTechnical,IsBehavioral,IsCase,IsVirtual,InPerson")] InterviewerSignup signupInterviewer, bool Lunch,
            string Email, string Company, string FirstName, string LastName)
        {
            SelectedTimeslotIds ??= [];

            var signedInUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var theirClass = GetClass(User.IsInRole(RolesConstants.StudentRole));
            var eligibleStartTimeslots = await _context.Timeslots
                .Where(x => x.IsInterviewer && x.IsActive)
                .Include(y => y.Event)
                .Where(x => x.Event.IsActive && x.Event.For221 != theirClass)
                .ToListAsync();
            var timeslots = (await _participantSchedulingService.ComposeEligibleInterviewerTimeslotsAsync(
                eligibleStartTimeslots)).ToList();

            //prepare vm in case of errors
            SignupInterviewerTimeslotsViewModel vm = new()
            {
                Timeslots = timeslots,
                EventDays = _participantSchedulingService.ComposeEventDays(timeslots, SelectedTimeslotIds),
                SignupInterviewer = signupInterviewer,
                EventDates = await _context.Events
                    .Where(x => x.IsActive)
                    .ToListAsync(),
                EventDateDictionary = timeslots.ToDictionary(timeslot => timeslot.Id, timeslot => SelectedTimeslotIds.Contains(timeslot.Id)),
                SelectedTimeslotIds = SelectedTimeslotIds,
                Lunch = Lunch,
                FirstName = FirstName,
                LastName = LastName,
                Email = Email,
                Company = Company
            };

            if (string.IsNullOrEmpty(FirstName))
            {
                ModelState.AddModelError("FirstName", "First Name is required.");
            }

            if (string.IsNullOrEmpty(LastName))
            {
                ModelState.AddModelError("LastName", "Last Name is required.");
            }

            if (string.IsNullOrEmpty(Email))
            {
                ModelState.AddModelError("Email", "Email is required.");
            }

            if (string.IsNullOrEmpty(Company))
            {
                ModelState.AddModelError("Company", "Company is required.");
            }

            // Check whether at least one interview type is selected
            if (!signupInterviewer.IsTechnical && !signupInterviewer.IsBehavioral && !signupInterviewer.IsCase)
            {
                ModelState.AddModelError("InterviewerSignup.IsTechnical", "Please select at least one checkbox");
            }

            // Check whether at least one timeslot is selected
            if (SelectedTimeslotIds.Length == 0)
            {
                ModelState.AddModelError(nameof(SelectedTimeslotIds), "Please select at least one timeslot");
                return View(vm);
            }

            if (ModelState.ErrorCount > 0)
            {
                return View(vm);
            }

            var selectedTimeslotsById = timeslots
                .Where(timeslot => SelectedTimeslotIds.Contains(timeslot.Id))
                .ToDictionary(timeslot => timeslot.Id);
            var invalidSelections = SelectedTimeslotIds
                .Where(id => !selectedTimeslotsById.ContainsKey(id))
                .ToList();

            if (invalidSelections.Count > 0)
            {
                ModelState.AddModelError(nameof(SelectedTimeslotIds), "One or more selected timeslots are no longer available. Refresh the page and try again.");
                return View(vm);
            }

            var requestedTimeslotIds = SelectedTimeslotIds
                .Distinct()
                .ToArray();

            var existingUser = await _userManager.FindByEmailAsync(Email);
            ApplicationUser user;
            if (existingUser is not null && string.IsNullOrEmpty(signedInUserId))
            {
                ModelState.AddModelError(nameof(Email), "An account already exists for this email. Sign in to add interviewer availability.");
                return View(vm);
            }

            if (!string.IsNullOrEmpty(signedInUserId))
            {
                user = await _userManager.FindByIdAsync(signedInUserId)
                    ?? throw new InvalidOperationException("The signed-in account no longer exists.");
            }
            else
            {
                user = new ApplicationUser { FirstName = FirstName, LastName = LastName, Email = Email, UserName = Email, Company = Company };
                var result = await _accountInvitationService.CreateAndInviteAsync(user, RolesConstants.InterviewerRole);
                if (!result.Succeeded)
                {
                    foreach (var error in result.Errors)
                    {
                        ModelState.AddModelError(string.Empty, error.Description);
                    }

                    return View(vm);
                }
            }
            if (!await _userManager.IsInRoleAsync(user, RolesConstants.InterviewerRole))
            {
                var roleResult = await _userManager.AddToRoleAsync(user, RolesConstants.InterviewerRole);
                if (!roleResult.Succeeded)
                {
                    foreach (var error in roleResult.Errors)
                    {
                        ModelState.AddModelError(string.Empty, error.Description);
                    }

                    return View(vm);
                }
            }

            var alreadySelected = await _context.InterviewerTimeslots
                .AnyAsync(timeslot => timeslot.InterviewerSignup.InterviewerId == user.Id &&
                    requestedTimeslotIds.Contains(timeslot.TimeslotId));
            if (alreadySelected)
            {
                ModelState.AddModelError(nameof(SelectedTimeslotIds), "One or more selected timeslots have already been selected.");
                return View(vm);
            }

            if (user.Company == null)
            {
                user.Company = Company;
                await _userManager.UpdateAsync(user);
            }

            string userId = user.Id;
            var userName = await _userManager.Users
                .Where(u => u.Id == userId)
                .Select(u => new { u.FirstName, u.LastName, u.Email })
                .FirstOrDefaultAsync();
            var dates = selectedTimeslotsById.Values
                .Select(timeslot => timeslot.EventId)
                .Distinct()
                .ToList();

            //does the interview already have an existing signup?
            var existingSignupInterviewer = await _context.InterviewerSignups.FirstOrDefaultAsync(si =>
                    si.InPerson == signupInterviewer.InPerson &&
                    si.InterviewerId == userId);

            var post = new InterviewerSignup();

            //if they do, make sure they don't need a new location
            if (existingSignupInterviewer != null)
            {
                post = existingSignupInterviewer;
                foreach (int date in dates)
                {
                    if (!_context.InterviewerLocations.Any(x => x.InterviewerId == existingSignupInterviewer.InterviewerId && x.EventId == date))
                    {
                        var interviewerPreference = GetLocation(existingSignupInterviewer.InPerson);

                        _context.Add(new InterviewerLocation
                        {
                            LocationId = null,
                            InterviewerId = userId,
                            Preference = interviewerPreference,
                            EventId = date
                        });

                        await _context.SaveChangesAsync();
                    }
                }

            } //if they don't, make a new interview signup (most of the time, this will run)
            else
            {
                var interviewtype = GetType(signupInterviewer.IsBehavioral, signupInterviewer.IsTechnical, signupInterviewer.IsCase);

                post = new InterviewerSignup
                {
                    InterviewerId = userId,
                    FirstName = userName?.FirstName ?? "Deleted user",
                    LastName = userName?.LastName ?? string.Empty,
                    InPerson = signupInterviewer.InPerson,
                    IsVirtual = !signupInterviewer.InPerson,
                    IsBehavioral = signupInterviewer.IsBehavioral,
                    IsTechnical = signupInterviewer.IsTechnical,
                    IsCase = signupInterviewer.IsCase,
                    Lunch = signupInterviewer.InPerson && Lunch,
                    Type = interviewtype
                };

                var interviewerPreference = GetLocation(signupInterviewer.InPerson);

                //make signup
                _context.Add(post);
                await _context.SaveChangesAsync();

                //make locations
                foreach (int date in dates)
                {
                    _context.Add(new InterviewerLocation
                    {
                        LocationId = null,
                        InterviewerId = userId,
                        Preference = interviewerPreference,
                        EventId = date
                    });
                    await _context.SaveChangesAsync();
                }
            }

            var emailTimes = new List<InterviewerTimeslot>();

            //add sits
            foreach (int id in requestedTimeslotIds)
            {
                var timeslot = new InterviewerTimeslot
                {
                    TimeslotId = id,
                    InterviewerSignupId = post.Id
                };
                _context.Add(timeslot);
                emailTimes.Add(new InterviewerTimeslot
                {
                    TimeslotId = id,
                    Timeslot = selectedTimeslotsById[id],
                    InterviewerSignupId = post.Id,
                    InterviewerSignup = post
                });
            }
            await _context.SaveChangesAsync();

            //prepare and send email
            var sortedTimes = emailTimes
                .OrderBy(ve => ve.TimeslotId)
                .ToList();

            if (userName?.Email is { Length: > 0 } emailAddress)
            {
                await ComposeEmail(
                    userName.FirstName ?? "Deleted user",
                    userName.LastName ?? string.Empty,
                    emailAddress,
                    sortedTimes);
            }
            else
            {
                // The user has chosen the established behavior: skip notifications for deleted or uncontactable users.
            }

            return RedirectToAction("Index", "Home");
        }

        // GET: SignupInterviewerTimeslots/Edit/5
        [Authorize(Roles = RolesConstants.InterviewerRole + "," + RolesConstants.AdministrationRoles)]
        public async Task<IActionResult> Edit(int id)
        {
            if (id == 0 || _context.InterviewerTimeslots == null)
            {
                return BadRequest();
            }

            var signupInterviewer = await _context.InterviewerSignups.FindAsync(id);
            if (signupInterviewer == null)
            {
                return NotFound();
            }

            if (!IsAvailabilityAdministrator() && signupInterviewer.InterviewerId != _userManager.GetUserId(User))
            {
                return BadRequest(new ForbiddenException());
            }

            var theirTimeslots = await _context.InterviewerTimeslots
                .Include(x => x.Timeslot)
                .ThenInclude(x => x.Event)
                .Where(x => x.InterviewerSignupId == signupInterviewer.Id)
                .Select(x => x.TimeslotId)
                .ToListAsync();

            var theirClass = GetClass(User.IsInRole(RolesConstants.StudentRole));
            var eligibleStartTimeslots = await _context.Timeslots
                .Include(y => y.Event)
                .Where(x => x.IsInterviewer && x.IsActive &&
                    x.Event.IsActive && x.Event.For221 != theirClass)
                .ToListAsync();
            var timeslots = (await _participantSchedulingService.ComposeEligibleInterviewerTimeslotsAsync(
                eligibleStartTimeslots)).ToList();

            var dates = await _context.Events
                .Where(x => x.IsActive)
                .ToListAsync();

            var shouldBeChecked = new Dictionary<int, bool>();

            foreach (var timeslot in timeslots)
            {
                shouldBeChecked.Add(timeslot.Id, theirTimeslots.Contains(timeslot.Id));
            }

            var vm = new SignupInterviewerTimeslotsViewModel()
            {
                Timeslots = timeslots,
                EventDays = _participantSchedulingService.ComposeEventDays(timeslots, theirTimeslots),
                EventDates = dates,
                SignupInterviewer = signupInterviewer,
                EventDateDictionary = shouldBeChecked,
                Lunch = signupInterviewer.Lunch ?? false,
                SignedUp = false
            };

            return View(vm);
        }

        // POST: SignupInterviewerTimeslots/Edit/5
        // To protect from overposting attacks, enable the specific properties you want to bind to.
        // For more details, see http://go.microsoft.com/fwlink/?LinkId=317598.
        //currently not used -sam
        [Authorize(Roles = RolesConstants.InterviewerRole + "," + RolesConstants.AdministrationRoles)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int[] SelectedTimeslotIds,
            [Bind("Id,InterviewerId,IsTechnical,IsBehavioral,IsCase,IsVirtual,InPerson")] InterviewerSignup signupInterviewer, bool Lunch)
        {
            if (signupInterviewer == null)
            {
                return NotFound();
            }

            SelectedTimeslotIds ??= [];
            var existingSignupInterviewer = await _context.InterviewerSignups
                .FirstOrDefaultAsync(x => x.Id == signupInterviewer.Id);
            if (existingSignupInterviewer is null)
            {
                return Conflict("The interviewer signup was changed or deleted. Refresh the page and try again.");
            }

            if (!IsAvailabilityAdministrator() && existingSignupInterviewer.InterviewerId != _userManager.GetUserId(User))
            {
                return BadRequest(new ForbiddenException());
            }

            var user = await _userManager.FindByIdAsync(existingSignupInterviewer.InterviewerId);
            var theirClass = GetClass(User.IsInRole(RolesConstants.StudentRole));
            var eligibleStartTimeslots = await _context.Timeslots
                .Where(x => x.IsInterviewer && x.IsActive)
                .Include(y => y.Event)
                .Where(x => x.Event.IsActive && x.Event.For221 != theirClass)
                .ToListAsync();
            var eligibleTimeslots = (await _participantSchedulingService.ComposeEligibleInterviewerTimeslotsAsync(
                eligibleStartTimeslots)).ToList();
            var invalidSelections = SelectedTimeslotIds
                .Where(id => eligibleTimeslots.All(timeslot => timeslot.Id != id))
                .ToList();
            if (invalidSelections.Count > 0)
            {
                ModelState.AddModelError(nameof(SelectedTimeslotIds), "One or more selected timeslots are no longer available. Refresh the page and try again.");
            }

            var selectedTimeslots = eligibleTimeslots
                .Where(timeslot => SelectedTimeslotIds.Contains(timeslot.Id))
                .ToList();
            var dates = selectedTimeslots
                .Select(timeslot => (int?)timeslot.EventId)
                .Distinct()
                .ToList();

            SignupInterviewerTimeslotsViewModel vm = new()
            {
                Timeslots = eligibleTimeslots,
                EventDays = _participantSchedulingService.ComposeEventDays(eligibleTimeslots, SelectedTimeslotIds),
                SignupInterviewer = signupInterviewer,
                EventDates = await _context.Events
                    .Where(x => x.IsActive)
                    .ToListAsync(),
                EventDateDictionary = eligibleTimeslots.ToDictionary(timeslot => timeslot.Id, timeslot => SelectedTimeslotIds.Contains(timeslot.Id)),
                SelectedTimeslotIds = SelectedTimeslotIds,
                SignedUp = false,
                Lunch = Lunch
            };

            // Check whether at least one checkbox is selected
            if (!signupInterviewer.IsTechnical && !signupInterviewer.IsBehavioral && !signupInterviewer.IsCase)
            {
                ModelState.AddModelError("InterviewerSignup.IsTechnical", "Please select at least one checkbox");
                return View(vm);
            }

            // Check whether at least one timeslot is selected
            if (SelectedTimeslotIds.Length == 0)
            {
                ModelState.AddModelError(nameof(SelectedTimeslotIds), "Please select at least one timeslot");
                return View(vm);
            }

            if (!ModelState.IsValid)
            {
                return View(vm);
            }

            var interviewtype = GetType(signupInterviewer.IsBehavioral, signupInterviewer.IsTechnical, signupInterviewer.IsCase);
            var interviewerPreference = GetLocation(signupInterviewer.InPerson);

            _context.Entry(existingSignupInterviewer).CurrentValues.SetValues(new
            {
                FirstName = user?.FirstName ?? "Deleted user",
                LastName = user?.LastName ?? string.Empty,
                InPerson = signupInterviewer.InPerson,
                IsVirtual = !signupInterviewer.InPerson,
                IsBehavioral = signupInterviewer.IsBehavioral,
                IsTechnical = signupInterviewer.IsTechnical,
                IsCase = signupInterviewer.IsCase,
                Lunch = signupInterviewer.InPerson && Lunch,
                InterviewType = interviewtype
            });

            await _context.SaveChangesAsync();

            var existingSits = await _context.InterviewerTimeslots
                .Where(x => x.InterviewerSignupId == existingSignupInterviewer.Id)
                .ToListAsync();
            var requestedTimeslotIds = SelectedTimeslotIds.ToHashSet();

            //add any new timeslots that were checked
            foreach (int id in requestedTimeslotIds)
            {
                if (existingSits.Any(sit => sit.TimeslotId == id))
                {
                    continue;
                }

                _context.Add(new InterviewerTimeslot
                {
                    TimeslotId = id,
                    InterviewerSignupId = existingSignupInterviewer.Id
                });
            }

            //remove any timeslots that were unchecked
            foreach (InterviewerTimeslot sit in existingSits)
            {
                if (!requestedTimeslotIds.Contains(sit.TimeslotId))
                {
                    _context.Remove(sit);
                }
            }

            var existingLocations = await _context.InterviewerLocations
                .Where(location => location.InterviewerId == existingSignupInterviewer.InterviewerId)
                .ToListAsync();
            var otherAvailabilityEventIds = await _context.InterviewerTimeslots
                .Where(timeslot => timeslot.InterviewerSignup.InterviewerId == existingSignupInterviewer.InterviewerId &&
                    timeslot.InterviewerSignupId != existingSignupInterviewer.Id)
                .Select(timeslot => timeslot.Timeslot.EventId)
                .Distinct()
                .ToListAsync();
            foreach (var location in existingLocations)
            {
                if (dates.Contains(location.EventId))
                {
                    location.Preference = interviewerPreference;
                }
                else if (location.EventId is null || !otherAvailabilityEventIds.Contains(location.EventId.Value))
                {
                    _context.Remove(location);
                }
            }

            foreach (var date in dates.Where(date => existingLocations.All(location => location.EventId != date)))
            {
                _context.Add(new InterviewerLocation
                {
                    LocationId = null,
                    InterviewerId = existingSignupInterviewer.InterviewerId,
                    Preference = interviewerPreference,
                    EventId = date
                });
            }
            await _context.SaveChangesAsync();

            if (IsAvailabilityAdministrator())
            {
                return RedirectToAction("Index", "SignupInterviewers");
            }

            return RedirectToAction("Index", "Home");
        }

        [HttpGet]
        [Authorize(Roles = RolesConstants.AdministrationRoles)]
        public async Task<IActionResult> CreateForInterviewer()
        {
            return View(await BuildManualInterviewerSignupViewModelAsync());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RolesConstants.AdministrationRoles)]
        public async Task<IActionResult> CreateForInterviewer(int[] SelectedTimeslotIds,
            [Bind("IsTechnical,IsBehavioral,IsCase,IsVirtual,InPerson")] InterviewerSignup signupInterviewer, bool Lunch, string InterviewerId)
        {
            SelectedTimeslotIds ??= [];
            signupInterviewer ??= new InterviewerSignup();

            if (!signupInterviewer.IsTechnical && !signupInterviewer.IsBehavioral && !signupInterviewer.IsCase)
            {
                ModelState.AddModelError("InterviewerSignup.IsTechnical", "Please select at least one checkbox");
            }

            if (SelectedTimeslotIds.Length == 0)
            {
                ModelState.AddModelError(nameof(SelectedTimeslotIds), "Please select at least one timeslot.");
            }

            if (string.IsNullOrWhiteSpace(InterviewerId))
            {
                ModelState.AddModelError(nameof(InterviewerId), "Please select an interviewer.");
            }

            var user = string.IsNullOrWhiteSpace(InterviewerId)
                ? null
                : await _userManager.FindByIdAsync(InterviewerId);
            if (user is null || !await _userManager.IsInRoleAsync(user, RolesConstants.InterviewerRole))
            {
                ModelState.AddModelError(nameof(InterviewerId), "The selected account is not an interviewer.");
            }

            var selectedIds = SelectedTimeslotIds.Distinct().ToArray();
            var eligibleStartTimeslots = await _context.Timeslots
                .Include(timeslot => timeslot.Event)
                .Where(timeslot => timeslot.IsInterviewer && timeslot.IsActive && timeslot.Event.IsActive)
                .OrderBy(timeslot => timeslot.Event.Date)
                .ThenBy(timeslot => timeslot.Time)
                .ToListAsync();
            var eligibleTimeslots = await _participantSchedulingService.ComposeEligibleInterviewerTimeslotsAsync(eligibleStartTimeslots);
            var timeslots = eligibleTimeslots.Where(timeslot => selectedIds.Contains(timeslot.Id)).ToList();
            if (timeslots.Count != selectedIds.Length)
            {
                ModelState.AddModelError(nameof(SelectedTimeslotIds), "One or more selected timeslots are no longer available. Refresh the page and try again.");
            }

            if (!ModelState.IsValid)
            {
                return View(await BuildManualInterviewerSignupViewModelAsync(
                    InterviewerId,
                    selectedIds,
                    signupInterviewer,
                    Lunch));
            }

            var existingTimeslot = await _context.InterviewerTimeslots
                .AnyAsync(timeslot => timeslot.InterviewerSignup.InterviewerId == InterviewerId && selectedIds.Contains(timeslot.TimeslotId));
            if (existingTimeslot)
            {
                ModelState.AddModelError(nameof(SelectedTimeslotIds), "One or more selected timeslots have already been selected for this interviewer.");
                return View(await BuildManualInterviewerSignupViewModelAsync(
                    InterviewerId,
                    selectedIds,
                    signupInterviewer,
                    Lunch));
            }

            var inPerson = signupInterviewer.InPerson;
            var existingSignupInterviewer = await _context.InterviewerSignups.FirstOrDefaultAsync(si =>
                si.InterviewerId == InterviewerId && si.InPerson == inPerson);

            InterviewerSignup post;
            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                if (existingSignupInterviewer is not null)
                {
                    post = existingSignupInterviewer;
                }
                else
                {
                    post = new InterviewerSignup
                    {
                        InterviewerId = InterviewerId,
                        FirstName = user!.FirstName ?? "Deleted user",
                        LastName = user.LastName ?? string.Empty,
                        InPerson = inPerson,
                        IsVirtual = !inPerson,
                        IsBehavioral = signupInterviewer.IsBehavioral,
                        IsTechnical = signupInterviewer.IsTechnical,
                        IsCase = signupInterviewer.IsCase,
                        Lunch = inPerson && Lunch,
                        Type = GetType(signupInterviewer.IsBehavioral, signupInterviewer.IsTechnical, signupInterviewer.IsCase)
                    };
                    _context.InterviewerSignups.Add(post);
                    await _context.SaveChangesAsync();
                }

                var selectedEventIds = timeslots.Select(timeslot => timeslot.EventId).Distinct().ToArray();
                var existingLocationEventIds = await _context.InterviewerLocations
                    .Where(location => location.InterviewerId == InterviewerId &&
                        location.EventId.HasValue && selectedEventIds.Contains(location.EventId.Value))
                    .Select(location => location.EventId!.Value)
                    .ToListAsync();
                _context.InterviewerLocations.AddRange(selectedEventIds
                    .Except(existingLocationEventIds)
                    .Select(eventId => new InterviewerLocation
                    {
                        LocationId = null,
                        InterviewerId = InterviewerId,
                        Preference = GetLocation(inPerson),
                        EventId = eventId
                    }));
                _context.InterviewerTimeslots.AddRange(timeslots.Select(timeslot => new InterviewerTimeslot
                {
                    TimeslotId = timeslot.Id,
                    InterviewerSignupId = post.Id
                }));
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (DbUpdateException)
            {
                await transaction.RollbackAsync();
                ModelState.AddModelError(nameof(SelectedTimeslotIds), "The interviewer availability could not be saved. Refresh the page and try again.");
                return View(await BuildManualInterviewerSignupViewModelAsync(
                    InterviewerId,
                    selectedIds,
                    signupInterviewer,
                    Lunch));
            }

            return RedirectToAction("Index", "SignupInterviewers");
        }

        private async Task<SignupInterviewerTimeslotsViewModel> BuildManualInterviewerSignupViewModelAsync(
            string? interviewerId = null,
            IEnumerable<int>? selectedTimeslotIds = null,
            InterviewerSignup? signupInterviewer = null,
            bool lunch = false)
        {
            var eligibleStartTimeslots = await _context.Timeslots
                .Include(timeslot => timeslot.Event)
                .Where(timeslot => timeslot.IsInterviewer && timeslot.IsActive && timeslot.Event.IsActive)
                .OrderBy(timeslot => timeslot.Event.Date)
                .ThenBy(timeslot => timeslot.Time)
                .ToListAsync();
            var timeslots = (await _participantSchedulingService.ComposeEligibleInterviewerTimeslotsAsync(eligibleStartTimeslots)).ToList();
            var users = await _userManager.GetUsersInRoleAsync(RolesConstants.InterviewerRole);

            return new SignupInterviewerTimeslotsViewModel
            {
                Timeslots = timeslots,
                EventDays = _participantSchedulingService.ComposeEventDays(timeslots, selectedTimeslotIds),
                EventDates = timeslots.Select(timeslot => timeslot.Event).Distinct().ToList(),
                Interviewers = users
                    .Select(user => new SelectListItem
                    {
                        Value = user.Id,
                        Text = $"{user.FirstName} {user.LastName}",
                        Selected = user.Id == interviewerId
                    })
                    .OrderBy(interviewer => interviewer.Text)
                    .ToList(),
                InterviewerId = interviewerId ?? string.Empty,
                SelectedTimeslotIds = selectedTimeslotIds?.ToArray() ?? [],
                SignupInterviewer = signupInterviewer ?? new InterviewerSignup(),
                Lunch = lunch,
                SignedUp = false
            };
        }

        // GET: SignupInterviewerTimeslots/Delete/5
        [Authorize(Roles = RolesConstants.AdministrationRoles)]
        public async Task<IActionResult> Delete(int? id)
        {
            if (id == null || _context.InterviewerTimeslots == null)
            {
                return NotFound();
            }

            var signupInterviewerTimeslot = await _context.InterviewerTimeslots
                .Include(s => s.InterviewerSignup)
                .Include(s => s.Timeslot)
                .ThenInclude(y => y.Event)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (signupInterviewerTimeslot == null)
            {
                return NotFound();
            }

            return View(signupInterviewerTimeslot);
        }

        // POST: SignupInterviewerTimeslots/Delete/5
        [Authorize(Roles = RolesConstants.AdministrationRoles)]
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var signupInterviewerTimeslot = await _context.InterviewerTimeslots
                .Include(timeslot => timeslot.InterviewerSignup)
                .Include(timeslot => timeslot.Timeslot)
                .SingleOrDefaultAsync(timeslot => timeslot.Id == id);
            if (signupInterviewerTimeslot != null)
            {
                await DeleteAvailabilityAndCleanUpAsync([signupInterviewerTimeslot]);
            }

            return RedirectToAction(nameof(Index));
        }

        private bool SignupInterviewerTimeslotExists(int id)
        {
            return (_context.InterviewerTimeslots?.Any(e => e.Id == id)).GetValueOrDefault();
        }

        private async Task ComposeEmail(string fn, string ln, string email, List<InterviewerTimeslot> emailTimes)
        {
            var timeRanges = new ControlBreakInterviewer(_userManager);
            var groupedEvents = await timeRanges.ToTimeRanges(emailTimes);
            List<string> calendarEvents = new();

            var times = "";
            foreach (TimeRangeViewModel interview in groupedEvents)
            {
                DateTime combinedStart = CombineDateWithTimeString(interview.Date, interview.StartTime);
                DateTime combinedEnd = CombineDateWithTimeString(interview.Date, interview.EndTime);
                var plainBytes = Encoding.UTF8.GetBytes(CreateCalendarEvent(combinedStart, combinedEnd));
                string newEvent = Convert.ToBase64String(plainBytes);
                calendarEvents.Add(newEvent);
                times += interview.StartTime + " - " + interview.EndTime + " on " + interview.Date.ToString(@"M/dd/yyyy") + "<br>";
            }

            ASendAnEmail emailer = new InterviewerSignupConfirmation();
            await emailer.SendEmailAsync(_emailTransport, _superUserEmail, "Interviewer Sign-Up Confirmation", email, fn, times, calendarEvents);

            string fullName = fn + " " + ln;

            ASendAnEmail emailNotification = new InterviewerSignupNotification();
            await emailNotification.SendEmailAsync(_emailTransport, _superUserEmail, "Interviewer Sign-Up Notification: " + fullName, _superUserEmail, fullName, times, null);
        }

        [Authorize(Roles = RolesConstants.InterviewerRole)]
        public async Task<IActionResult> UserDelete(int? id)
        {
            if (id == null || _context.InterviewerTimeslots == null)
            {
                return NotFound();
            }

            var signupInterviewerTimeslot = await _context.InterviewerTimeslots
                .Include(s => s.InterviewerSignup)
                .Include(s => s.Timeslot).ThenInclude(y => y.Event)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (signupInterviewerTimeslot == null)
            {
                return NotFound();
            }

            if (signupInterviewerTimeslot.InterviewerSignup.InterviewerId != User.FindFirstValue(ClaimTypes.NameIdentifier))
            {
                return NotFound();
            }

            return View(signupInterviewerTimeslot);
        }

        // POST: SignupInterviewerTimeslots/UserDelete/5
        [Authorize(Roles = RolesConstants.InterviewerRole)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UserDeleteConfirmed(int id)
        {
            var signupInterviewerTimeslot = await _context.InterviewerTimeslots
                .Include(s => s.InterviewerSignup)
                .Include(s => s.Timeslot)
                .ThenInclude(y => y.Event)
                .FirstOrDefaultAsync(m => m.Id == id);
            if (signupInterviewerTimeslot != null && signupInterviewerTimeslot.InterviewerSignup.InterviewerId == User.FindFirstValue(ClaimTypes.NameIdentifier))
            {
                await DeleteAvailabilityAndCleanUpAsync([signupInterviewerTimeslot]);
            }
            return RedirectToAction("Index", "Home");
        }

        [Authorize(Roles = RolesConstants.InterviewerRole + "," + RolesConstants.AdministrationRoles)]
        public async Task<IActionResult> UserDeleteRange(int id)
        {
            // Check if the timeslotIds array is empty or null
            if (id == 0)
            {
                return NotFound();
            }

            // Get the timeslots to delete
            var timeslotsToDelete = await _context.InterviewerTimeslots
                .Include(x => x.InterviewerSignup)
                .Include(x => x.Timeslot)
                .ThenInclude(x => x.Event)
                .Where(t => t.InterviewerSignupId == id)
                .ToListAsync();

            // Check if the query worked
            if (timeslotsToDelete == null || timeslotsToDelete.Count == 0)
            {
                return NotFound();
            }

            //Make sure the person trying to delete the timeslots is an admin or the user themselves
            if (timeslotsToDelete.All(e => e.InterviewerSignup.InterviewerId == User.FindFirstValue(ClaimTypes.NameIdentifier)) ||
                IsAvailabilityAdministrator())
            {
                var viewModel = new TimeRangeViewModel
                {
                    StartTime = timeslotsToDelete.First().Timeslot.Time.ToString(@"h\:mm tt"),
                    EndTime = timeslotsToDelete.Last().Timeslot.Time.AddMinutes(30).ToString(@"h\:mm tt"),
                    SignupInterviewerId = id
                };

                return View(viewModel);
            }
            else
            {
                return NotFound();
            }
        }

        [Authorize(Roles = RolesConstants.InterviewerRole + "," + RolesConstants.AdministrationRoles)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UserDeleteRangeConfirmed(int id)
        {
            if (id == 0)
            {
                return NotFound();
            }

            // Get the timeslots to delete
            var timeslotsToDelete = await _context.InterviewerTimeslots
                .Include(x => x.InterviewerSignup)
                .Include(x => x.Timeslot)
                .Where(t => t.InterviewerSignupId == id)
                .ToListAsync();

            if (timeslotsToDelete.Count == 0)
            {
                return NotFound();
            }

            if (timeslotsToDelete.All(e => e.InterviewerSignup.InterviewerId == User.FindFirstValue(ClaimTypes.NameIdentifier)) ||
            IsAvailabilityAdministrator())
            {
                await DeleteAvailabilityAndCleanUpAsync(timeslotsToDelete);
                TempData["StatusMessage"] = "Your interviewer availability was cancelled.";

                if (IsAvailabilityAdministrator())
                {
                    return RedirectToAction("Index", "SignupInterviewers");
                }
                return RedirectToAction("Index", "Home");
            }

            return NotFound();
        }

        [Authorize(Roles = RolesConstants.AdministrationRoles)]
        public async Task<IActionResult> DeleteRange(int[] timeslots)
        {
            // Check if the timeslotIds array is empty or null
            if (timeslots == null || timeslots.Length == 0)
            {
                return NotFound();
            }

            var requestedTimeslotIds = timeslots.Distinct().ToArray();
            var timeslotsToDelete = await _context.InterviewerTimeslots
                .Include(x => x.InterviewerSignup)
                .Include(x => x.Timeslot)
                .ThenInclude(x => x.Event)
                .Where(t => requestedTimeslotIds.Contains(t.Id))
                .OrderBy(t => t.Timeslot.Time)
                .ToListAsync();

            if (!IsSingleInterviewerRange(timeslotsToDelete, requestedTimeslotIds.Length))
            {
                return NotFound();
            }

            var date = timeslotsToDelete[0].Timeslot.Event.Date;

            var viewModel = new TimeRangeViewModel
            {
                Date = date,
                StartTime = timeslotsToDelete.First().Timeslot.Time.ToString(@"h\:mm tt"),
                EndTime = timeslotsToDelete.Last().Timeslot.Time.AddMinutes(30).ToString(@"h\:mm tt"),
                TimeslotIds = requestedTimeslotIds.ToList()
            };


            return View("DeleteRange", viewModel);
        }

        [Authorize(Roles = RolesConstants.AdministrationRoles)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteRangeConfirmed(int[] timeslots)
        {
            if (timeslots is null || timeslots.Length == 0)
            {
                return NotFound();
            }

            var requestedTimeslotIds = timeslots.Distinct().ToArray();
            var timeslotsToDelete = await _context.InterviewerTimeslots
                .Include(x => x.InterviewerSignup)
                .Include(x => x.Timeslot)
                .ThenInclude(x => x.Event)
                .Where(t => requestedTimeslotIds.Contains(t.Id))
                .OrderBy(t => t.Timeslot.Time)
                .ToListAsync();

            if (!IsSingleInterviewerRange(timeslotsToDelete, requestedTimeslotIds.Length))
            {
                return NotFound();
            }

            await DeleteAvailabilityAndCleanUpAsync(timeslotsToDelete);
            TempData["StatusMessage"] = "Interviewer availability cancelled.";

            return RedirectToAction("Index", "SignupInterviewerTimeslots");
        }

        private bool IsAvailabilityAdministrator()
            => User.IsInRole(RolesConstants.AdminRole) || User.IsInRole(RolesConstants.SystemAdminRole);

        private static bool IsSingleInterviewerRange(List<InterviewerTimeslot> timeslots, int requestedCount)
        {
            if (timeslots.Count == 0 || timeslots.Count != requestedCount)
            {
                return false;
            }

            var first = timeslots[0];
            return timeslots.All(timeslot =>
                    timeslot.InterviewerSignupId == first.InterviewerSignupId &&
                    timeslot.Timeslot.EventId == first.Timeslot.EventId)
                && timeslots.Zip(timeslots.Skip(1), (current, next) =>
                    next.Timeslot.Time == current.Timeslot.Time.AddMinutes(30)).All(isAdjacent => isAdjacent);
        }

        private async Task DeleteAvailabilityAndCleanUpAsync(IEnumerable<InterviewerTimeslot> availability)
        {
            var selected = availability.ToList();
            if (selected.Count == 0)
            {
                return;
            }

            var interviewerId = selected[0].InterviewerSignup.InterviewerId;
            var affectedEventIds = selected.Select(timeslot => timeslot.Timeslot.EventId).Distinct().ToArray();
            await using var transaction = await _context.Database.BeginTransactionAsync();
            _context.InterviewerTimeslots.RemoveRange(selected);
            await _context.SaveChangesAsync();

            var remainingEventIds = await _context.InterviewerTimeslots
                .Where(timeslot => timeslot.InterviewerSignup.InterviewerId == interviewerId && affectedEventIds.Contains(timeslot.Timeslot.EventId))
                .Select(timeslot => timeslot.Timeslot.EventId)
                .Distinct()
                .ToListAsync();
            _context.InterviewerLocations.RemoveRange(_context.InterviewerLocations
                .Where(location => location.InterviewerId == interviewerId && location.EventId.HasValue &&
                    affectedEventIds.Contains(location.EventId.Value) && !remainingEventIds.Contains(location.EventId.Value)));

            if (!await _context.InterviewerTimeslots.AnyAsync(timeslot => timeslot.InterviewerSignup.InterviewerId == interviewerId))
            {
                _context.InterviewerSignups.RemoveRange(_context.InterviewerSignups.Where(signup => signup.InterviewerId == interviewerId));
            }

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        private static DateTime CombineDateWithTimeString(DateTime date, string timeString)
        {
            DateTime dateTime = DateTime.ParseExact(timeString, "h:mm tt", CultureInfo.InvariantCulture);
            TimeSpan timeSpan = dateTime.TimeOfDay;
            return date.Date + timeSpan;
        }

        private static string CreateCalendarEvent(DateTime start, DateTime end)
        {

            var stringBuilder = new StringBuilder();

            stringBuilder.AppendLine("BEGIN:VCALENDAR");
            stringBuilder.AppendLine("VERSION:2.0");
            stringBuilder.AppendLine("PRODID:-//YourCompany//YourProduct//EN"); // Optional identifier
            stringBuilder.AppendLine("BEGIN:VTIMEZONE");
            stringBuilder.AppendLine("TZID:America/Chicago");
            stringBuilder.AppendLine("BEGIN:DAYLIGHT");
            stringBuilder.AppendLine("TZOFFSETFROM:-0600");
            stringBuilder.AppendLine("TZOFFSETTO:-0500");
            stringBuilder.AppendLine("TZNAME:CDT");
            stringBuilder.AppendLine("DTSTART:19700308T020000");
            stringBuilder.AppendLine("RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU");
            stringBuilder.AppendLine("END:DAYLIGHT");
            stringBuilder.AppendLine("BEGIN:STANDARD");
            stringBuilder.AppendLine("TZOFFSETFROM:-0500");
            stringBuilder.AppendLine("TZOFFSETTO:-0600");
            stringBuilder.AppendLine("TZNAME:CST");
            stringBuilder.AppendLine("DTSTART:19701101T020000");
            stringBuilder.AppendLine("RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU");
            stringBuilder.AppendLine("END:STANDARD");
            stringBuilder.AppendLine("END:VTIMEZONE");
            stringBuilder.AppendLine("BEGIN:VEVENT");
            stringBuilder.AppendLine("UID:" + Guid.NewGuid());
            stringBuilder.AppendFormat("DTSTAMP:{0:yyyyMMddTHHmmssZ}\r\n", DateTime.UtcNow); // Added DTSTAMP
            stringBuilder.AppendLine("SEQUENCE:0"); // Added SEQUENCE for indicating the version of the event
            stringBuilder.AppendFormat("DTSTART;TZID=America/Chicago:{0:yyyyMMddTHHmmss}\r\n", start);
            stringBuilder.AppendFormat("DTEND;TZID=America/Chicago:{0:yyyyMMddTHHmmss}\r\n", end);
            stringBuilder.AppendLine("SUMMARY:Mock Interviews");
            stringBuilder.AppendLine("BEGIN:VALARM");
            stringBuilder.AppendLine("TRIGGER:-P14D"); // 14 days before
            stringBuilder.AppendLine("ACTION:DISPLAY");
            stringBuilder.AppendLine("DESCRIPTION:Reminder");
            stringBuilder.AppendLine("END:VALARM");
            // Add a reminder for 3 days before the event
            stringBuilder.AppendLine("BEGIN:VALARM");
            stringBuilder.AppendLine("TRIGGER:-P3D"); // 3 days before
            stringBuilder.AppendLine("ACTION:DISPLAY");
            stringBuilder.AppendLine("DESCRIPTION:Reminder");
            stringBuilder.AppendLine("END:VALARM");
            // Add a reminder for 30 minutes before the event
            stringBuilder.AppendLine("BEGIN:VALARM");
            stringBuilder.AppendLine("TRIGGER:-PT30M"); // 30 minutes before
            stringBuilder.AppendLine("ACTION:DISPLAY");
            stringBuilder.AppendLine("DESCRIPTION:Reminder");
            stringBuilder.AppendLine("END:VALARM");
            stringBuilder.AppendLine("END:VEVENT");
            stringBuilder.AppendLine("END:VCALENDAR");


            return stringBuilder.ToString();
        }
        private static For221 GetClass(bool c)
        {
            if (c)
            {
                return For221.n;
            }
            return For221.y;
        }
        private static string GetLocation(bool l)
        {
            if (l)
            {
                return InterviewLocationConstants.InPerson;
            }
            return InterviewLocationConstants.IsVirtual;
        }
        private static string GetType(bool b, bool t, bool c)
        {
            if (b && t && c)
            {
                return InterviewTypeConstants.Behavioral + ", " + InterviewTypeConstants.Technical + ", " + InterviewTypeConstants.Case;
            }
            else if (b && t)
            {
                return InterviewTypeConstants.Behavioral + ", " + InterviewTypeConstants.Technical;
            }
            else if (b && c)
            {
                return InterviewTypeConstants.Behavioral + ", " + InterviewTypeConstants.Case;
            }
            else if (t && c)
            {
                return InterviewTypeConstants.Technical + ", " + InterviewTypeConstants.Case;
            }
            else if (b)
            {
                return InterviewTypeConstants.Behavioral;
            }
            else if (t)
            {
                return InterviewTypeConstants.Technical;
            }
            else if (c)
            {
                return InterviewTypeConstants.Case;
            }
            return "";
        }
    }
}
