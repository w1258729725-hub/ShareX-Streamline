#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using ShareX.HelpersLib;
using System.Threading.Tasks;

namespace ShareX
{
    internal class ShareXUpdateManager : GitHubUpdateManager
    {
        public UpdateChannel UpdateChannel { get; set; }

        /// <summary>
        /// This is a second development build, so it never queries the upstream releases. Every caller gets a
        /// checker that reports "up to date" without touching the network.
        /// </summary>
        public override GitHubUpdateChecker CreateUpdateChecker() => new DisabledUpdateChecker();

        private sealed class DisabledUpdateChecker : GitHubUpdateChecker
        {
            public DisabledUpdateChecker() : base("ShareX", "ShareX")
            {
            }

            public override Task CheckUpdateAsync()
            {
                Status = UpdateStatus.UpToDate;
                return Task.CompletedTask;
            }
        }
    }
}