//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if WINUI3
namespace Telegram.Common.Recording
{
    public partial class ChatRecordSession
    {
        public string CurrentRecordingFilePath => _engine.CurrentFilePath;
    }

    public partial class ChatRecordEngine
    {
        public string CurrentFilePath => _file?.Path;
    }
}
#endif
