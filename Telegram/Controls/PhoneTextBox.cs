//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Common;
using Telegram.Entities;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Controls
{
    public partial class PhoneTextBox : TextBox
    {
        private string _previousText = "+";
        private int _selectionStart = 1;

        private bool _formatting;

        private Country _country;

        public PhoneTextBox()
        {
            DefaultStyleKey = typeof(PhoneTextBox);

            Text = "+";

            TextChanging += OnTextChanging;
            TextChanged += OnTextChanged;
        }

        private void OnTextChanging(TextBox sender, TextBoxTextChangingEventArgs args)
        {
            if (_formatting)
            {
                return;
            }

            var text = Text;
            var caret = SelectionStart;

            var removedSeparator = text.Length == _previousText.Length - 1
                && caret < _previousText.Length
                && _previousText[caret] == ' '
                && text == _previousText.Remove(caret, 1);

            var formatted = PhoneNumber.FormatInput(text, caret, removedSeparator, out _selectionStart);
            UpdateCountry(formatted);
            SetFormattedText(formatted);
        }

        // The length alone: the log travels with crash reports, and the text is a phone number.
        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            Logger.Info($"Length: {Text.Length}");
            SelectionStart = _selectionStart;
        }

        private void SetFormattedText(string formatted)
        {
            _formatting = true;

            if (Text != formatted)
            {
                Text = formatted;
            }

            SelectionStart = _selectionStart;

            _formatting = false;
            _previousText = formatted;
        }

        private void UpdateCountry(string formatted)
        {
            var digits = formatted.Replace(" ", string.Empty).TrimStart('+');

            var groups = PhoneNumber.Parse(digits);
            if (groups.Length < 1)
            {
                _country = null;
                Country = null;
                return;
            }

            var code = digits.Substring(0, groups[0]);

            // Several countries share a code (+1, +7): keep the one the user picked.
            if (_country?.PhoneCode == code)
            {
                return;
            }

            Country.KeyedCountries.TryGetValue(code, out Country value);

            _country = value;
            Country = value;
        }

        #region Country

        public Country Country
        {
            get => (Country)GetValue(CountryProperty);
            set => SetValue(CountryProperty, value);
        }

        public static readonly DependencyProperty CountryProperty =
            DependencyProperty.Register("Country", typeof(Country), typeof(PhoneTextBox), new PropertyMetadata(null, OnCountryChanged));

        private static void OnCountryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((PhoneTextBox)d).OnCountryChanged((Country)e.NewValue, (Country)e.OldValue);
        }

        private void OnCountryChanged(Country newValue, Country oldValue)
        {
            if (newValue?.PhoneCode == _country?.PhoneCode)
            {
                _country = newValue;
                return;
            }

            if (newValue == null)
            {
                _country = null;
                return;
            }

            // Picking a country replaces the code and keeps the national number typed so far.
            var digits = Text.Replace(" ", string.Empty).TrimStart('+');
            var national = _country != null && digits.StartsWith(_country.PhoneCode, StringComparison.Ordinal)
                ? digits.Substring(_country.PhoneCode.Length)
                : string.Empty;

            _country = newValue;

            var text = newValue.PhoneCode + national;
            SetFormattedText(PhoneNumber.FormatInput(text, text.Length, false, out _selectionStart));
        }

        #endregion
    }
}
