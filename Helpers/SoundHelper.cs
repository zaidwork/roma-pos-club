using System;
using System.Media;
using System.Threading.Tasks;

namespace DoubleShoter.Helpers
{
    public static class SoundHelper
    {
        public static void PlaySuccess()
        {
            if (!SettingsHelper.Current.EnableSounds) return;
            Task.Run(() =>
            {
                try { SystemSounds.Asterisk.Play(); } catch { }
            });
        }

        public static void PlayReject()
        {
            if (!SettingsHelper.Current.EnableSounds) return;
            Task.Run(() =>
            {
                try { SystemSounds.Hand.Play(); } catch { }
            });
        }

        public static void PlayClick()
        {
            // Keep keypad clicks smooth and silent without harsh Windows PC motherboard beeps
        }
    }
}
