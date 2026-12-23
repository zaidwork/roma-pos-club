using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DoubleShoter.DataAccess;
using DoubleShoter.Models;

namespace DoubleShoter.ViewModels
{
    public partial class LoginViewModel : ObservableObject
    {
        private readonly MainViewModel _mainViewModel;

        [ObservableProperty]
        private string _pinInput = string.Empty;

        [ObservableProperty]
        private string _statusMessage = string.Empty;

        [ObservableProperty]
        private bool _isOpeningShiftState = false;

        [ObservableProperty]
        private string _startingCashInput = string.Empty;

        private User? _pendingUser = null;

        public LoginViewModel(MainViewModel mainViewModel)
        {
            _mainViewModel = mainViewModel;
        }

        [RelayCommand]
        public void AppendNumber(string number)
        {
            if (string.IsNullOrEmpty(number)) return;
            string norm = DoubleShoter.Helpers.NumberParser.NormalizeDigits(number);
            if (string.IsNullOrEmpty(norm)) return;

            DoubleShoter.Helpers.SoundHelper.PlayClick();
            StatusMessage = string.Empty;
            if (IsOpeningShiftState)
            {
                StartingCashInput += norm;
            }
            else
            {
                if (PinInput.Length < 8)
                {
                    PinInput += norm;
                    if (PinInput.Length >= 4)
                    {
                        var user = DatabaseHelper.Authenticate(PinInput);
                        if (user != null || PinInput.Length == 8)
                        {
                            ProcessLogin();
                        }
                    }
                }
            }
        }

        [RelayCommand]
        public void AppendDecimal()
        {
            if (IsOpeningShiftState)
            {
                DoubleShoter.Helpers.SoundHelper.PlayClick();
                StatusMessage = string.Empty;
                if (string.IsNullOrEmpty(StartingCashInput))
                {
                    StartingCashInput = "0.";
                }
                else if (!StartingCashInput.Contains('.'))
                {
                    StartingCashInput += ".";
                }
            }
        }

        [RelayCommand]
        private void Backspace()
        {
            DoubleShoter.Helpers.SoundHelper.PlayClick();
            if (IsOpeningShiftState)
            {
                if (StartingCashInput.Length > 0)
                    StartingCashInput = StartingCashInput.Substring(0, StartingCashInput.Length - 1);
            }
            else
            {
                if (PinInput.Length > 0)
                    PinInput = PinInput.Substring(0, PinInput.Length - 1);
            }
        }

        [RelayCommand]
        private void Clear()
        {
            DoubleShoter.Helpers.SoundHelper.PlayClick();
            if (IsOpeningShiftState)
            {
                if (string.IsNullOrEmpty(StartingCashInput))
                {
                    CancelOpenShift();
                }
                else
                {
                    StartingCashInput = string.Empty;
                }
            }
            else
            {
                PinInput = string.Empty;
            }
        }

        [RelayCommand]
        private void CancelOpenShift()
        {
            DoubleShoter.Helpers.SoundHelper.PlayClick();
            IsOpeningShiftState = false;
            StartingCashInput = string.Empty;
            PinInput = string.Empty;
            _pendingUser = null;
            StatusMessage = string.Empty;
        }

        [RelayCommand]
        private void Submit()
        {
            if (IsOpeningShiftState)
            {
                ConfirmOpenShift();
            }
            else
            {
                ProcessLogin();
            }
        }

        private void ProcessLogin()
        {
            if (PinInput.Length == 0)
            {
                StatusMessage = "الرجاء إدخال رمز الدخول";
                return;
            }

            var user = DatabaseHelper.Authenticate(PinInput);
            if (user == null)
            {
                StatusMessage = "رمز الدخول غير صحيح";
                PinInput = string.Empty;
                DoubleShoter.Helpers.SoundHelper.PlayReject();
                return;
            }

            // 🛡️ Strict Role Segregation: Waiters can only use the Waiter Web App
            string normalizedRole = (user.Role ?? string.Empty).Trim();
            if (normalizedRole.Equals("Waiter", StringComparison.OrdinalIgnoreCase) ||
                normalizedRole == "جارسون" ||
                normalizedRole == "جرسون")
            {
                StatusMessage = "عذراً، هذا الحساب مخصص لتطبيق الجارسون على الهاتف فقط.";
                PinInput = string.Empty;
                DoubleShoter.Helpers.SoundHelper.PlayReject();
                return;
            }

            _pendingUser = user;

            // 💼 Check active shift across the system
            var currentShift = DatabaseHelper.GetActiveShift();
            if (currentShift == null)
            {
                // No open shift in the system: Ask for starting cash & open shift seamlessly
                IsOpeningShiftState = true;
                StartingCashInput = "0";
                StatusMessage = "الرجاء إدخال المبلغ الابتدائي لافتتاح الوردية والصندوق";
            }
            else
            {
                // 👑 Admin always has immediate access to the currently active shift
                if (MainViewModel.IsAdminRole(user.Role))
                {
                    LoginSuccess(user, currentShift);
                    return;
                }

                // Block other cashiers from entering another cashier's shift
                if (currentShift.CashierId != user.Id)
                {
                    var allUsers = DatabaseHelper.GetUsers();
                    var activeUser = allUsers.FirstOrDefault(u => u.Id == currentShift.CashierId);
                    string activeName = activeUser?.Username ?? "موظف آخر";
                    
                    StatusMessage = $"الوردية مفتوحة حالياً باسم ({activeName}). يرجى الدخول بحسابه لإغلاقها.";
                    PinInput = string.Empty;
                    DoubleShoter.Helpers.SoundHelper.PlayReject();
                    _pendingUser = null;
                    return;
                }

                LoginSuccess(user, currentShift);
            }
        }

        private void ConfirmOpenShift()
        {
            if (string.IsNullOrWhiteSpace(StartingCashInput))
            {
                StartingCashInput = "0";
            }

            if (!DoubleShoter.Helpers.NumberParser.TryParseDouble(StartingCashInput, out double startingCash))
            {
                StatusMessage = "المبلغ المدخل غير صالح";
                return;
            }

            if (startingCash < 0)
            {
                StatusMessage = "المبلغ الابتدائي لا يمكن أن يكون سالباً";
                return;
            }

            if (_pendingUser == null) return;

            try
            {
                DatabaseHelper.OpenShift(_pendingUser.Id, startingCash);
                DatabaseHelper.LogAction(_pendingUser.Id, _pendingUser.Username, "افتتاح وردية", $"تم افتتاح وردية جديدة بمبلغ ابتدائي {startingCash:F2} ₪");
                var activeShift = DatabaseHelper.GetActiveShift();
                if (activeShift != null)
                {
                    LoginSuccess(_pendingUser, activeShift);
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"خطأ أثناء فتح الوردية: {ex.Message}";
            }
        }

        private void LoginSuccess(User user, Shift? shift)
        {
            DoubleShoter.Helpers.SoundHelper.PlaySuccess();
            DatabaseHelper.LogAction(user.Id, user.Username, "تسجيل دخول", $"تسجيل دخول المستخدم بنجاح (الدور: {user.Role})");
            _mainViewModel.CurrentUser = user;
            _mainViewModel.ActiveShift = shift;
            
            // Navigate based on role
            if (MainViewModel.IsAdminRole(user.Role))
            {
                _mainViewModel.NavigateToAdmin();
            }
            else
            {
                _mainViewModel.NavigateToPOS();
            }
        }

        [RelayCommand]
        private void ExitApplication()
        {
            System.Windows.Application.Current.Shutdown();
        }
    }
}
