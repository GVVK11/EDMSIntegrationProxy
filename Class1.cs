using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Xml;

namespace EDMSIntegrationProxy
{
    public class Class1
    {
        // ── Server settings ──────────────────────────────────────────────────
        private const string EndpointUrl = "http://localhost/EDMSIntegrationDummy/DocumentManagementStreamingService.asmx";

        // ── WS-Security credentials (from dummy server Web.config) ───────────
        private const string WssUsername = "edmsuser";
        private const string WssPassword = "edmspass";

        // ── EDMS application credentials (sent in loginRequest body) ─────────
        private const string NetworkType = "0";
        private const string TargetLibrary = "RTALIB";
        private const string LoginUsername = "edmsuser";
        private const string LoginPassword = "edmspass";

        // ── Document settings ────────────────────────────────────────────────
        private const string DocProfile = "SSRS_REPORTS";
        private const string DocAppType = "ACROBAT";

        // ── Chunk size: 4 MB raw = safe under 20 MB base64 limit ─────────────
        private const int ChunkSize = 4 * 1024 * 1024;

        // ── SOAP / XML namespaces ────────────────────────────────────────────
        private const string SchemaNs = "http://www.rta.ae/EDMSStreamingService/XMLSchema";
        private const string WsseNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
        private const string PasswordType = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordText";

        // =====================================================================
        //  PUBLIC METHOD - call this to upload a PDF
        // =====================================================================
        public static string UploadPdfToEDMS(byte[] pdfBytes, Dictionary<string, string> metadata = null)
        {
            // STEP 1: Login
            Console.WriteLine("Step 1: Login...");
            string token = Login();
            Console.WriteLine("Login OK. Token: " + token);

            // STEP 2: GetWriteStreamId
            Console.WriteLine("Step 2: GetWriteStreamId...");
            string streamId, documentId;
            GetWriteStreamId(token, metadata, out streamId, out documentId);
            Console.WriteLine("streamId: " + streamId);
            Console.WriteLine("documentId: " + documentId);

            // STEP 3: WriteStream (chunked)
            Console.WriteLine("Step 3: WriteStream...");
            WriteStream(streamId, pdfBytes);

            // STEP 4: CommitStream
            Console.WriteLine("Step 4: CommitStream...");
            CommitStream(token, streamId, documentId);

            Console.WriteLine("SUCCESS. DocumentId = " + documentId);
            return documentId;
        }

        // =====================================================================
        //  STEP 1 - Login
        // =====================================================================
        private static string Login()
        {
            string soap = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Header>
    {BuildWssHeader()}
  </soap:Header>
  <soap:Body>
    <loginRequest xmlns=""{SchemaNs}"">
      <networkType>{NetworkType}</networkType>
      <targetLibrary>{TargetLibrary}</targetLibrary>
      <username>{LoginUsername}</username>
      <password>{LoginPassword}</password>
    </loginRequest>
  </soap:Body>
</soap:Envelope>";

            string response = SendRequest("Login", soap);
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(response);

            XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("ns", SchemaNs);

            string token = doc.SelectSingleNode("//ns:token", ns)?.InnerText;
            if (string.IsNullOrEmpty(token))
                throw new Exception("Login failed - no token returned. Response: " + response);

            return token;
        }

        // =====================================================================
        //  STEP 2 - GetWriteStreamId
        // =====================================================================
        private static void GetWriteStreamId(string token, Dictionary<string, string> metadata,
                                             out string streamId, out string documentId)
        {
            // Build metadata XML
            string metaXml = "";
            if (metadata != null)
            {
                foreach (var kv in metadata)
                    metaXml += $"<nameValue><name>{kv.Key}</name><value>{kv.Value}</value></nameValue>";
            }

            string soap = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Header>
    {BuildWssHeader()}
  </soap:Header>
  <soap:Body>
    <getWriteStreamIdRequest xmlns=""{SchemaNs}"">
      <token>{token}</token>
      <documentProfile>{DocProfile}</documentProfile>
      <targetLibrary>{TargetLibrary}</targetLibrary>
      <documentApplicationType>{DocAppType}</documentApplicationType>
      <documentMetadata>{metaXml}</documentMetadata>
    </getWriteStreamIdRequest>
  </soap:Body>
</soap:Envelope>";

            string response = SendRequest("GetWriteStreamId", soap);
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(response);

            XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("ns", SchemaNs);

            streamId = doc.SelectSingleNode("//ns:streamId", ns)?.InnerText;
            documentId = doc.SelectSingleNode("//ns:documentId", ns)?.InnerText;

            if (string.IsNullOrEmpty(streamId))
                throw new Exception("GetWriteStreamId failed. Response: " + response);
        }

        // =====================================================================
        //  STEP 3 - WriteStream (loop in chunks)
        // =====================================================================
        private static void WriteStream(string streamId, byte[] pdfBytes)
        {
            int totalBytes = pdfBytes.Length;
            int offset = 0;
            int chunkNum = 0;

            do
            {
                int len = Math.Min(ChunkSize, totalBytes - offset);
                if (len < 0) len = 0;

                byte[] chunk = new byte[len];
                if (len > 0)
                    Buffer.BlockCopy(pdfBytes, offset, chunk, 0, len);

                string base64Chunk = Convert.ToBase64String(chunk);

                string soap = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Header>
    {BuildWssHeader()}
  </soap:Header>
  <soap:Body>
    <writeStreamRequest xmlns=""{SchemaNs}"">
      <streamId>{streamId}</streamId>
      <streamBuffer>{base64Chunk}</streamBuffer>
    </writeStreamRequest>
  </soap:Body>
</soap:Envelope>";

                string response = SendRequest("WriteStream", soap);
                XmlDocument doc = new XmlDocument();
                doc.LoadXml(response);

                XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
                ns.AddNamespace("ns", SchemaNs);

                string bytesWritten = doc.SelectSingleNode("//ns:bytesWritten", ns)?.InnerText;

                chunkNum++;
                offset += len;
                Console.WriteLine("Chunk " + chunkNum + " OK. bytesWritten: " + bytesWritten);
            }
            while (offset < totalBytes);

            Console.WriteLine("WriteStream done. Total chunks: " + chunkNum);
        }

        // =====================================================================
        //  STEP 4 - CommitStream
        // =====================================================================
        private static void CommitStream(string token, string streamId, string documentId)
        {
            string soap = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Header>
    {BuildWssHeader()}
  </soap:Header>
  <soap:Body>
    <commitStreamRequest xmlns=""{SchemaNs}"">
      <token>{token}</token>
      <streamId>{streamId}</streamId>
      <documentId>{documentId}</documentId>
      <documentProfile>{DocProfile}</documentProfile>
      <targetLibrary>{TargetLibrary}</targetLibrary>
    </commitStreamRequest>
  </soap:Body>
</soap:Envelope>";

            string response = SendRequest("CommitStream", soap);
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(response);

            XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("ns", SchemaNs);

            string statusCode = doc.SelectSingleNode("//ns:statusCode", ns)?.InnerText;
            string statusMessage = doc.SelectSingleNode("//ns:statusMessage", ns)?.InnerText;

            Console.WriteLine("CommitStream status: " + statusCode + " - " + statusMessage);

            if (statusCode != "0")
                throw new Exception("CommitStream failed: " + statusMessage);
        }

        // =====================================================================
        //  WS-Security header - added to every request
        // =====================================================================
        private static string BuildWssHeader()
        {
            return $@"<wsse:Security xmlns:wsse=""{WsseNs}"" soap:mustUnderstand=""1""
                       xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <wsse:UsernameToken>
    <wsse:Username>{WssUsername}</wsse:Username>
    <wsse:Password Type=""{PasswordType}"">{WssPassword}</wsse:Password>
  </wsse:UsernameToken>
</wsse:Security>";
        }

        // =====================================================================
        //  HTTP sender - posts SOAP request and returns response XML
        // =====================================================================
        private static string SendRequest(string action, string soapEnvelope)
        {
            byte[] body = Encoding.UTF8.GetBytes(soapEnvelope);

            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(EndpointUrl);
            request.Method = "POST";
            request.ContentType = "text/xml; charset=utf-8";
            request.ContentLength = body.Length;
            request.Headers.Add("SOAPAction", "\"" + action + "\"");
            request.Timeout = 300000;

            using (Stream s = request.GetRequestStream())
                s.Write(body, 0, body.Length);

            try
            {
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch (WebException ex) when (ex.Response != null)
            {
                // Read the error body (SOAP fault comes back as HTTP 500)
                using (StreamReader reader = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8))
                    return reader.ReadToEnd();
            }
        }
    }
}

/*
 //Initialcode
using System;
using System.Collections.Generic;
using EDMSIntegrationProxy.EDMSIntegration;

namespace EDMSIntegrationProxy
{
    public class Class1
    {
        // Chunk size: 4 MB raw = safe under the 20 MB base64 limit per chunk
        private const int ChunkSize = 4 * 1024 * 1024;

        // These match the dummy server credentials
        private const string NetworkType = "0";
        private const string TargetLibrary = "RTALIB";
        private const string Username = "edmsuser";
        private const string Password = "edmspass";
        private const string DocProfile = "SSRS_REPORTS";
        private const string DocAppType = "ACROBAT";

        /// <summary>
        /// Uploads a PDF to EDMS.
        /// Pass the raw PDF bytes. Returns the EDMS documentId on success.
        /// </summary>
        public static string UploadPdfToEDMS(byte[] pdfBytes, Dictionary<string, string> metadata = null)
        {
            // Uses the endpoint from app.config automatically
            var client = new DocumentManagementStreamingServiceSoapClient(
                "DocumentManagementStreamingServiceSoap");

            // ── STEP 1: Login ────────────────────────────────────────────
            Console.WriteLine("Step 1: Login...");

            var loginReq = new LoginRequest
            {
                networkType = NetworkType,
                targetLibrary = TargetLibrary,
                username = Username,
                password = Password
            };

            LoginResponse loginResp = client.Login(loginReq);
            string token = loginResp.token;

            Console.WriteLine("Login OK. Token: " + token);

            // ── STEP 2: GetWriteStreamId ─────────────────────────────────
            Console.WriteLine("Step 2: GetWriteStreamId...");

            // Build metadata list
            var nameValues = new List<nameValue>();
            if (metadata != null)
            {
                foreach (var kv in metadata)
                    nameValues.Add(new nameValue { name = kv.Key, value = kv.Value });
            }

            var getStreamReq = new GetWriteStreamIdRequest
            {
                token = token,
                documentProfile = DocProfile,
                targetLibrary = TargetLibrary,
                documentApplicationType = DocAppType,
                documentMetadata = nameValues.ToArray()
            };

            GetWriteStreamIdResponse streamResp = client.GetWriteStreamId(getStreamReq);
            string streamId = streamResp.streamId;
            string documentId = streamResp.documentId;

            Console.WriteLine("streamId: " + streamId);
            Console.WriteLine("documentId: " + documentId);

            // ── STEP 3: WriteStream (send PDF in chunks) ─────────────────
            Console.WriteLine("Step 3: WriteStream...");

            int totalBytes = pdfBytes.Length;
            int offset = 0;
            int chunkNum = 0;

            do
            {
                int len = Math.Min(ChunkSize, totalBytes - offset);
                if (len < 0) len = 0;

                byte[] chunk = new byte[len];
                if (len > 0)
                    Buffer.BlockCopy(pdfBytes, offset, chunk, 0, len);

                // EDMS expects base64 encoded bytes
                string base64Chunk = Convert.ToBase64String(chunk);

                var writeReq = new WriteStreamRequest
                {
                    streamId = streamId,
                    streamBuffer = base64Chunk
                };

                WriteStreamResponse writeResp = client.WriteStream(writeReq);

                chunkNum++;
                offset += len;
                Console.WriteLine("Chunk " + chunkNum + " OK. bytesWritten: " + writeResp.bytesWritten);
            }
            while (offset < totalBytes);

            Console.WriteLine("WriteStream done. Chunks: " + chunkNum);

            // ── STEP 4: CommitStream ─────────────────────────────────────
            Console.WriteLine("Step 4: CommitStream...");

            var commitReq = new CommitStreamRequest
            {
                token = token,
                streamId = streamId,
                documentId = documentId,
                documentProfile = DocProfile,
                targetLibrary = TargetLibrary
            };

            CommitStreamResponse commitResp = client.CommitStream(commitReq);

            Console.WriteLine("Status: " + commitResp.statusCode + " - " + commitResp.statusMessage);

            if (commitResp.statusCode != "0")
                throw new Exception("CommitStream failed: " + commitResp.statusMessage);

            Console.WriteLine("SUCCESS. DocumentId = " + documentId);
            return documentId;
        }
    }
}
*/