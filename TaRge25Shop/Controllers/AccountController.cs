using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authentication;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using TaRge25Shop.Configuration;
using System.Diagnostics;
using TaRge25Shop.Core.Domain;
using TaRge25Shop.Core.Dto;
using TaRge25Shop.Core.ServiceInterface;
using TaRge25Shop.Models.Account;
using TaRge25Shop.Models;

namespace TaRge25Shop.Controllers
{
    public class AccountController : Controller
    {
        private const string GoogleLinkFlow = "GoogleLinkFlow";
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly IEmailServices _emailServices;

        public AccountController
            (
                UserManager<ApplicationUser> userManager,
                SignInManager<ApplicationUser> signInManager,
                IEmailServices emailServices
            )
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _emailServices = emailServices;
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult Register()
        {
            return View();
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> Register(RegisterVM vm)
        {
            if (ModelState.IsValid)
            {
                var user = new ApplicationUser
                {
                    UserName = vm.Email,
                    Name = vm.Name,
                    Email = vm.Email,
                    City = vm.City
                };

                var result = await _userManager.CreateAsync(user, vm.Password);

                if (result.Succeeded)
                {
                    var token = await _userManager.GenerateEmailConfirmationTokenAsync(user);

                    var confirmationLink =
                        Url.Action("ConfirmEmail", "Account",
                        new { userId = user.Id, token = token },
                        Request.Scheme);

                    EmailTokenDto newsignup = new();
                    newsignup.Token = token;
                    newsignup.Body = $"Please confirm your account by clicking this link: <a href='{confirmationLink}'>Confirm Email</a>";
                    newsignup.Subject = "SHOP Confirm your email";
                    newsignup.To = user.Email;

                    if (_signInManager.IsSignedIn(User) && User.IsInRole("Admin"))
                    {
                        return RedirectToAction("ListUsers", "Administration");
                    }

                    _emailServices.SendEmailWithToken(newsignup);
                    List<string> errordatas =
                        [
                        "Area", "Accounts",
                        "Issue", "Success",
                        "StatusMessage", "Registration Success",
                        "ActedOn", $"{vm.Email}",
                        "CreatedAccountData", $"{vm.Email}\n{vm.City}\n[password hidden]\n[password hidden]"
                        ];

                    ViewBag.ErrorData = errordatas;
                    ViewBag.ErrorTitle = "Registration Successful";
                    ViewBag.ErrorMessage = "Please check your email to confirm your account.";

                    return View("ConfirmationEmailMessage");
                }

                foreach (var error in result.Errors)
                {
                    ModelState.AddModelError("", error.Description);
                }
            }
            // If we got this far, something failed; redisplay the form
            return View();
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> ConfirmEmail(string UserId, string Token)
        {
            if (UserId == null || Token == null)
            {
                return RedirectToAction("Index", "Home");
            }

            //otsib ülesse kasutaja ID järgi
            var user = await _userManager.FindByIdAsync(UserId);
            if (user == null)
            {
                ViewBag.ErrorMessage = $"User ID {UserId} is invalid";
                return View("NotFound");
            }

            var result = await _userManager.ConfirmEmailAsync(user, Token);
            List<string> errordatas =
                [
                "Area", "Accounts",
                "Issue", "Success",
                "StatusMessage", "Email Confirmation Success",
                "ActedOn", $"{user.Email}",
                "ConfirmedEmailData", $"{user.Email}\n{user.City}\n[password hidden]\n[password hidden]"
                ];

            if (result.Succeeded)
            {
                errordatas = [
                "Area", "Accounts",
                "Issue", "Success",
                "StatusMessage", "Email Confirmation Success",
                "ActedOn", $"{user.Email}",
                "ConfirmedEmailData", $"{user.Email}\n{user.City}\n[password hidden]\n[password hidden]"
                ];
                ViewBag.ErrorMessage = errordatas;
                return View();
            }

            ViewBag.ErrorData = errordatas;
            ViewBag.ErrorTitle = "Email cannot be confirmed";
            ViewBag.ErrorMessage = "Please contact support for assistance.";

            return View("Error", new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> Login(string? returnUrl)
        {

            return View();
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> Login(LoginVM vm, string? returnUrl)
        {
            if (ModelState.IsValid)
            {
                var user = await _userManager.FindByEmailAsync(vm.Email);
                if (user != null && await _userManager.IsLockedOutAsync(user))
                {
                    return View("AccountLocked");
                }
                if (user != null && !user.EmailConfirmed && (await _userManager.CheckPasswordAsync(user, vm.Password)))
                {
                    ModelState.AddModelError(string.Empty, "Email not confirmed yet");
                    return View(vm);
                }
                var result = await _signInManager.PasswordSignInAsync(vm.Email, vm.Password, vm.RememberMe, lockoutOnFailure: true);
                if (result.Succeeded)
                {
                    if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                    {
                        return Redirect(returnUrl);
                    }
                    else
                    {
                        return RedirectToAction("Index", "Home");
                    }
                }
                if (result.IsLockedOut)
                {
                    return View("AccountLocked");
                }
                ModelState.AddModelError("", "Invalid login attempt");
            }
            // If we got this far, something failed; redisplay the form
            return View(vm);
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GoogleLogin(string? returnUrl)
        {
            if (User.Identity?.IsAuthenticated == true)
                return RedirectToAction(nameof(GoogleAccount));

            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

            var callbackUrl = Url.Action(nameof(GoogleLoginCallback), "Account", new { returnUrl });
            var properties = _signInManager.ConfigureExternalAuthenticationProperties("Google", callbackUrl);

            return Challenge(properties, "Google");
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GoogleLoginCallback(string? returnUrl)
        {
            try
            {
                var info = await _signInManager.GetExternalLoginInfoAsync();
                if (info == null || info.LoginProvider != "Google"
                    || info.AuthenticationProperties?.Items.ContainsKey(GoogleLinkFlow) == true)
                    return GoogleLoginError("Google sign-in could not be verified. Please try again.", returnUrl);

                var user = await _userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
                if (user == null)
                {
                    var email = info.Principal.FindFirstValue(ClaimTypes.Email);
                    var emailVerified = string.Equals(
                        info.Principal.FindFirstValue(GoogleAuthenticationConfiguration.EmailVerifiedClaim),
                        "true", StringComparison.OrdinalIgnoreCase);

                    if (string.IsNullOrWhiteSpace(email)
                        || !new EmailAddressAttribute().IsValid(email)
                        || !emailVerified)
                        return GoogleLoginError("Google did not provide a verified email address.", returnUrl);

                    // Matching email addresses alone must not merge existing accounts.
                    if (await _userManager.FindByEmailAsync(email) != null
                        || await _userManager.FindByNameAsync(email) != null)
                        return GoogleLoginError("An account already uses this email. Sign in with its existing method, then open Google account and choose Connect Google.", returnUrl);

                    user = new ApplicationUser
                    {
                        UserName = email,
                        Email = email,
                        EmailConfirmed = true,
                        Name = info.Principal.FindFirstValue(ClaimTypes.Name) ?? email,
                        City = string.Empty
                    };

                    var created = await _userManager.CreateAsync(user);
                    if (!created.Succeeded)
                        return GoogleLoginError("Your account could not be created. Please try again.", returnUrl);

                    var linked = await _userManager.AddLoginAsync(user, info);
                    if (!linked.Succeeded)
                    {
                        await _userManager.DeleteAsync(user);
                        return GoogleLoginError("Google could not be connected. Please try again.", returnUrl);
                    }
                }

                var result = await _signInManager.ExternalLoginSignInAsync(
                    info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: false);

                if (result.Succeeded)
                {
                    if (Url.IsLocalUrl(returnUrl))
                        return LocalRedirect(returnUrl!);

                    return RedirectToAction("Index", "Home");
                }

                if (result.IsLockedOut)
                    return View("AccountLocked");

                return GoogleLoginError("This account requires additional verification before signing in.", returnUrl);
            }
            finally
            {
                await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            }
        }

        private IActionResult GoogleLoginError(string message, string? returnUrl)
        {
            TempData["GoogleError"] = message;
            return RedirectToAction("Login", new { returnUrl });
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> GoogleAccount()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return Challenge();

            var linked = (await _userManager.GetLoginsAsync(user))
                .Any(login => login.LoginProvider == "Google");
            return View(linked);
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> LinkGoogle()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return Challenge();
            if ((await _userManager.GetLoginsAsync(user)).Any(login => login.LoginProvider == "Google"))
                return RedirectToAction(nameof(GoogleAccount));

            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            var callbackUrl = Url.Action(nameof(LinkGoogleCallback));
            // Identity binds this external sign-in to the local user who started it.
            var properties = _signInManager.ConfigureExternalAuthenticationProperties("Google", callbackUrl, user.Id);
            properties.Items[GoogleLinkFlow] = "true";
            properties.Items["prompt"] = "select_account";
            return Challenge(properties, "Google");
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> LinkGoogleCallback()
        {
            try
            {
                var user = await _userManager.GetUserAsync(User);
                if (user == null)
                    return Challenge();

                var info = await _signInManager.GetExternalLoginInfoAsync(user.Id);
                if (info == null || info.LoginProvider != "Google")
                    TempData["GoogleError"] = "Google could not be verified. Please try connecting again.";
                else if ((await _userManager.GetLoginsAsync(user)).Any(login => login.LoginProvider == "Google"))
                    TempData["GoogleError"] = "A Google account is already connected to this account.";
                else
                {
                    var result = await _userManager.AddLoginAsync(user, info);
                    if (result.Succeeded)
                        TempData["GoogleSuccess"] = "Google is now connected. You can use it to sign in.";
                    else
                        TempData["GoogleError"] = "Google could not be connected. It may already be connected to another account.";
                }

                return RedirectToAction(nameof(GoogleAccount));
            }
            finally
            {
                await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            }
        }

        [HttpPost]
        public async Task<IActionResult> Logout()
        {
            await _signInManager.SignOutAsync();
            return RedirectToAction("Index", "Home");
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult ForgotPassword()
        {
            return View();
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordVM vm)
        {
            if (ModelState.IsValid)
            {
                var user = await _userManager.FindByEmailAsync(vm.Email);
                if (user == null || !(await _userManager.IsEmailConfirmedAsync(user)))
                {
                    return View("ForgotPasswordConfirmation");
                }

                var token = await _userManager.GeneratePasswordResetTokenAsync(user);
                var passwordResetLink = Url.Action("ResetPassword", "Account", new { email = vm.Email, token = token }, Request.Scheme);
                var emailDto = new EmailTokenDto
                {
                    To = vm.Email,
                    Subject = "Password Reset",
                    Body = $"Please reset your password by clicking here: <a href='{passwordResetLink}'>Reset Password</a>",
                };

                _emailServices.SendEmailWithToken(emailDto);
                return View("ForgotPasswordConfirmation");
            }
            return View(vm);
        }

        [HttpGet]
        [AllowAnonymous]
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult ResetPassword(string email, string token)
        {
            if(email == null || token == null)
            {
                ModelState.AddModelError("", "Invalid password reset token");
            }

            return View(new ResetPasswordVM
            {
                Email = email ?? string.Empty,
                Token = token ?? string.Empty
            });
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> ResetPassword(ResetPasswordVM model)
        {
            if (ModelState.IsValid)
            {
                var user = await _userManager.FindByEmailAsync(model.Email);
                if (user == null)
                {
                    return RedirectToAction("ResetPasswordConfirmation");
                }
                var result = await _userManager.ResetPasswordAsync(user, model.Token, model.Password);
                if (result.Succeeded)
                {
                    return RedirectToAction("ResetPasswordConfirmation");
                }
                foreach (var error in result.Errors)
                {
                    ModelState.AddModelError("", error.Description);
                }
            }
            return View(model);
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult ResetPasswordConfirmation()
        {
            return View();
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult ChangePassword()
        {


            return View();
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> ChangePassword(ChangePasswordVM model)
        {
            if(ModelState.IsValid)
            {
                var user = await _userManager.GetUserAsync(User);

                //kui user on siis suuna login lehele
                if (user == null)
                {
                    return RedirectToAction("Login");
                }

                //var result muutuja tuleb kasutada meetodit ChangePasswordAsync, mis võtab parameetriteks user, vana parool ja uus parool
                var result = await _userManager.ChangePasswordAsync(user, model.CurrentPassword, model.NewPassword);
                if (result.Succeeded)
                {
                    await _signInManager.RefreshSignInAsync(user);
                    return View("ChangePasswordConfirmation");
                }
                foreach (var error in result.Errors)
                {
                    ModelState.AddModelError("", error.Description);
                }
            }
            return View(model);
        }

    }
}
