using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Negocio.Infraestructura;

namespace IVC.Tests
{
    [TestClass]
    public class ApplicationPathsTests
    {
        private static readonly Uri RequestUrl = new Uri("https://ivc.local/ivc/Startup.aspx");

        [DataTestMethod]
        [DataRow("/", "/ObrasEF.aspx", "/ObrasEF.aspx", true)]
        [DataRow("/", "/obrasef.aspx", "~/ObrasEF.aspx?x=1", true)]
        [DataRow("/", "/ObrasEF.aspx", "https://ivc.local/ObrasEF.aspx", true)]
        [DataRow("/", "/AbmlBarrio.aspx", "/ObrasEF.aspx", false)]
        [DataRow("/ivc", "/ivc/ObrasEF.aspx", "/ObrasEF.aspx", true)]
        [DataRow("/ivc", "/IVC/ObrasEF.aspx", "ObrasEF.aspx", true)]
        [DataRow("/ivc", "/ivc/ObrasEF.aspx", "https://ivc.local/IVC/ObrasEF.aspx?x=1", true)]
        [DataRow("/ivc", "/ivc/ObrasEF.aspx", "/ivc/ObrasEF.aspx", true)]
        [DataRow("/ivc", "/ivc/AbmlBarrio.aspx", "/ObrasEF.aspx", false)]
        [DataRow("/ivc", "/ivc/ivcx/ObrasEF.aspx", "/ObrasEF.aspx", false)]
        [DataRow("/ivc", "/ivc/ObrasEF.aspx/", "/ObrasEF.aspx", false)]
        [DataRow("/ivc", "/ivc/BdProyectos.aspx/Inicio.aspx", "/Inicio.aspx", false)]
        public void Permissions_ComparePathsRelativeToApplication(string appRoot, string requested, string allowed, bool expected)
        {
            Assert.AreEqual(expected, ApplicationPaths.IsAllowed(requested, new[] { null, "", allowed }, appRoot));
        }

        [TestMethod]
        public void Permissions_WithoutPages_Denies()
        {
            Assert.IsFalse(ApplicationPaths.IsAllowed("/ivc/ObrasEF.aspx", new string[0], "/ivc"));
        }

        [DataTestMethod]
        [DataRow("/ObrasEF.aspx", "/ObrasEF.aspx", "/ivc/ObrasEF.aspx")]
        [DataRow("ObrasEF.aspx", "/ObrasEF.aspx", "/ivc/ObrasEF.aspx")]
        [DataRow("~/ObrasEF.aspx", "/ObrasEF.aspx", "/ivc/ObrasEF.aspx")]
        [DataRow("/ivc/ObrasEF.aspx?x=1", "/ivc/ObrasEF.aspx?x=1", "/ivc/ObrasEF.aspx?x=1")]
        [DataRow("https://ivc.local/ivc/ObrasEF.aspx", "/ivc/ObrasEF.aspx", "/ivc/ObrasEF.aspx")]
        [DataRow("/ivcx/pagina", "/ivcx/pagina", "/ivc/ivcx/pagina")]
        [DataRow("https://ivc.local/otra-app/x", "/otra-app/x", "/ivc/")]
        [DataRow("https://otro-host/ivc/x", "/", "/ivc/")]
        [DataRow("//evil.com", "/", "/ivc/")]
        public void Destination_DependsOnApplicationRoot(string url, string atRoot, string underAlias)
        {
            Assert.AreEqual(atRoot, ApplicationPaths.LocalDestination(url, RequestUrl, "/"));
            Assert.AreEqual(underAlias, ApplicationPaths.LocalDestination(url, RequestUrl, "/ivc"));
        }

        [DataTestMethod]
        [DataRow("/ivc/../otra")]
        [DataRow("/ivc/%2e%2e/otra")]
        [DataRow("/ivc/.%2E/otra")]
        [DataRow("/ivc/..%2fotra")]
        [DataRow("/ivc/..%5cotra")]
        [DataRow("/ivc\\..\\otra")]
        [DataRow("../otra")]
        [DataRow("~/../otra")]
        [DataRow("https://ivc.local/ivc/../otra")]
        [DataRow("https://ivc.local/ivc/%2e%2e/otra")]
        [DataRow("https://ivc.local/ivc\\..\\otra")]
        [DataRow("https://ivc.local/ivc/..%2fotra")]
        [DataRow("https://ivc.local//evil.com")]
        public void Destination_UnderAlias_StaysInApplication(string url)
        {
            Assert.AreEqual("/ivc/", ApplicationPaths.LocalDestination(url, RequestUrl, "/ivc"));
        }

        [DataTestMethod]
        [DataRow(null)]
        [DataRow("")]
        [DataRow("/\t/evil.com")]
        [DataRow("/Obras EF.aspx")]
        [DataRow("\\\\evil.com")]
        [DataRow("/\\evil.com")]
        [DataRow("\\evil.com")]
        [DataRow("javascript:alert(1)")]
        [DataRow("ftp://ivc.local/x")]
        public void Destination_Rejected_GoesToApplicationRoot(string url)
        {
            Assert.AreEqual("/", ApplicationPaths.LocalDestination(url, RequestUrl, "/"));
            Assert.AreEqual("/ivc/", ApplicationPaths.LocalDestination(url, RequestUrl, "/ivc"));
        }

        [DataTestMethod]
        [DataRow("/ivc")]
        [DataRow("/IVC/")]
        [DataRow("~/")]
        [DataRow("/")]
        [DataRow("https://ivc.local/ivc")]
        public void Destination_ApplicationRoot_IsRecognizable(string url)
        {
            Assert.AreEqual(ApplicationPaths.Root("/ivc"), ApplicationPaths.LocalDestination(url, RequestUrl, "/ivc"));
        }

        [TestMethod]
        public void Destination_UnderAlias_KeepsQueryWithDots()
        {
            Assert.AreEqual("/ivc/ObrasEF.aspx?ruta=../x",
                ApplicationPaths.LocalDestination("/ObrasEF.aspx?ruta=../x", RequestUrl, "/ivc"));
        }

        [DataTestMethod]
        [DataRow("//evil.com")]
        [DataRow("~//evil.com")]
        [DataRow("~///evil.com")]
        [DataRow("~/\\evil.com")]
        [DataRow("https://ivc.local//evil.com")]
        [DataRow("https://ivc.local/\\evil.com")]
        public void Destination_IsNeverProtocolRelative(string url)
        {
            Assert.AreEqual("/", ApplicationPaths.LocalDestination(url, RequestUrl, "/"));
            StringAssert.StartsWith(ApplicationPaths.LocalDestination(url, RequestUrl, "/ivc"), "/ivc/");
        }

        [DataTestMethod]
        [DataRow("/", "/?x=1", true)]
        [DataRow("/", "~/?x=1", true)]
        [DataRow("/", "/#a", true)]
        [DataRow("/", "/ObrasEF.aspx?x=1", false)]
        [DataRow("/ivc", "/ivc?x=1", true)]
        [DataRow("/ivc", "/?x=1", true)]
        [DataRow("/ivc", "https://ivc.local/IVC/?x=1", true)]
        [DataRow("/ivc", "/ivc#a", true)]
        [DataRow("/ivc", "/ivc/ObrasEF.aspx?x=1", false)]
        public void FirstPage_ResolvingToRoot_IsRecognized(string appRoot, string url, bool expected)
        {
            var destination = ApplicationPaths.LocalDestination(url, RequestUrl, appRoot);

            Assert.AreEqual(expected, ApplicationPaths.IsRoot(destination, appRoot), destination);
        }

        [DataTestMethod]
        [DataRow("/mi app", "https://ivc.local/mi%20app/ObrasEF.aspx?x=1", "/mi app/ObrasEF.aspx?x=1")]
        [DataRow("/mi app", "https://ivc.local/mi app/ObrasEF.aspx", null)]
        [DataRow("/mi app", "/mi%20app/ObrasEF.aspx", "/mi app/ObrasEF.aspx")]
        [DataRow("/año", "https://ivc.local/a%C3%B1o/ObrasEF.aspx", "/año/ObrasEF.aspx")]
        [DataRow("/año", "https://ivc.local/A%c3%b1O/ObrasEF.aspx", "/año/ObrasEF.aspx")]
        [DataRow("/año", "https://ivc.local/año/ObrasEF.aspx", "/año/ObrasEF.aspx")]
        [DataRow("/año", "/año/ObrasEF.aspx", "/año/ObrasEF.aspx")]
        [DataRow("/año", "https://ivc.local/a%C3%B1ox/ObrasEF.aspx", "/año/")]
        [DataRow("/año", "https://ivc.local/a%C3%B1o/%2e%2e/otra", "/año/")]
        public void Destination_AliasWithSpacesOrNonAscii_IsRecognized(string appRoot, string url, string expected)
        {
            // null: la URL trae un espacio sin codificar y se rechaza como cualquier otra.
            Assert.AreEqual(expected ?? appRoot + "/", ApplicationPaths.LocalDestination(url, RequestUrl, appRoot));
        }

        [DataTestMethod]
        [DataRow("/mi app", "https://ivc.local/mi%20app/ObrasEF.aspx")]
        [DataRow("/año", "https://ivc.local/a%C3%B1o/ObrasEF.aspx")]
        public void AliasWithSpacesOrNonAscii_AtRootAndInPermissions(string appRoot, string url)
        {
            var withoutHost = url.Substring("https://ivc.local".Length);

            // En la raíz del sitio el path se conserva tal como llega.
            Assert.AreEqual(withoutHost, ApplicationPaths.LocalDestination(url, RequestUrl, "/"));
            Assert.IsTrue(ApplicationPaths.IsAllowed(appRoot + "/ObrasEF.aspx", new[] { url }, appRoot));
        }
    }
}
