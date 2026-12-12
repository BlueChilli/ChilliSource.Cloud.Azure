using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ChilliSource.Cloud.Azure
{
    /// <summary>
    /// Connection settings for <see cref="AzureRemoteStorage"/>.
    /// </summary>
    public class AzureStorageConfiguration
    {
        /// <summary>Storage account name; the endpoint is https://{AccountName}.blob.core.windows.net.</summary>
        public string AccountName { get; set; }
        /// <summary>Storage account access key (base64), used for shared key authentication and for signing SAS URLs.</summary>
        public string AccountKey { get; set; }
        /// <summary>Blob container name. Empty means the account's root container ($root).</summary>
        public string Container { get; set; }
    }
}
