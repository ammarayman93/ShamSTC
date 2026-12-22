using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.DTOs
{
    public class LoginDto
    {
        public string Username { get; set; }
        public string Password { get; set; }

        /// <summary>
        /// رقمُ الورقةِ التي وصلَتْ من ردٍّ سابقٍ (البندُ 4.6). لا تُرسَلُ حتى يُسألَ الاسمُ:
        /// من لم يتعثّرْ ثلاثَ مرّاتٍ لا يراهُ أيُّ من هذينِ الحقلَينِ.
        /// </summary>
        public string CaptchaId { get; set; }

        /// <summary>جوابُ السؤالِ الحسابيِّ — أرقامٌ فقط، وتُقبَلُ العربيةُ والهنديةُ معاً.</summary>
        public string CaptchaAnswer { get; set; }
    }
}