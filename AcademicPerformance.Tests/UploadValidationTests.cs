using System.IO.Compression;
using System.Text;
using AcademicPerformance.Application.Services;
using AcademicPerformance.Domain.Entities;
using AcademicPerformance.Domain.Enums;
using AcademicPerformance.Domain.Interfaces;
using FluentAssertions;
using Moq;

namespace AcademicPerformance.Tests;

public class UploadValidationTests
{
    private readonly Mock<IFileRepository> _files = new();
    private readonly Mock<IDocumentTextExtractor> _extractor = new();
    private readonly AppState _state;

    public UploadValidationTests()
    {
        var admin = new AppUser { Id = 1, Name = "مدير", Username = "admin", Password = "HASH", Role = UserRole.Admin };
        var users = new Mock<IUserRepository>();
        users.Setup(r => r.GetByUsername("admin")).Returns(admin);
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.Verify("123", "HASH")).Returns(true);

        _state = new AppState(users.Object, new Mock<ICourseRepository>().Object, _files.Object,
            new Mock<IEnrollmentRepository>().Object, new Mock<IQuizRepository>().Object, new Mock<IAttemptRepository>().Object,
            new Mock<IAnnouncementRepository>().Object, hasher.Object, new Mock<ISectionRepository>().Object,
            _extractor.Object, new LoginThrottle());
        _state.Login("admin", "123").Should().BeTrue(); // admin may upload to any course
    }

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << >> endobj\n%%EOF\n");

    private static byte[] Zip(params string[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create))
            foreach (var name in entries)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write("<x/>");
            }
        return ms.ToArray();
    }

    private static byte[] Docx => Zip("[Content_Types].xml", "word/document.xml");

    [Fact]
    public void ValidPdf_IsAcceptedAndSaved()
    {
        _state.ValidateUpload("lecture.pdf", Pdf).Should().BeNull();

        _state.AddFile(5, "lecture.pdf", "", 1, Pdf).Should().BeTrue();
        _files.Verify(r => r.Add(It.Is<CourseFile>(f => f.Name == "lecture.pdf" && f.ContentType == "application/pdf")), Times.Once);
    }

    [Fact]
    public void TextFileRenamedToPdf_IsRejectedAndNotSaved()
    {
        var text = Encoding.UTF8.GetBytes("just some notes, not a PDF");

        _state.ValidateUpload("notes.pdf", text).Should().Contain("لا يطابق امتداده");
        _state.AddFile(5, "notes.pdf", "", 1, text).Should().BeFalse();
        _files.Verify(r => r.Add(It.IsAny<CourseFile>()), Times.Never);
    }

    [Fact]
    public void EmptyFile_IsRejected()
    {
        _state.ValidateUpload("empty.pdf", Array.Empty<byte>()).Should().Contain("فارغ");
        _state.ValidateUpload("empty.pdf", 0).Should().Contain("فارغ"); // pre-check before reading
    }

    [Fact]
    public void OversizedFile_IsRejectedBeforeReading()
    {
        _state.ValidateUpload("big.pdf", AppState.MaxUploadBytes + 1).Should().Contain("10 ميجابايت");

        var big = new byte[AppState.MaxUploadBytes + 1];
        Pdf.CopyTo(big, 0);
        _state.ValidateUpload("big.pdf", big).Should().Contain("10 ميجابايت");
    }

    [Fact]
    public void ValidDocxAndPptx_AreAccepted()
    {
        _state.ValidateUpload("report.docx", Docx).Should().BeNull();
        _state.ValidateUpload("slides.pptx", Zip("[Content_Types].xml", "ppt/presentation.xml")).Should().BeNull();
    }

    [Fact]
    public void ZipWithoutOfficeStructure_OrWrongFolder_IsRejected()
    {
        _state.ValidateUpload("report.docx", Zip("readme.txt")).Should().Contain("لا يطابق امتداده");
        _state.ValidateUpload("slides.pptx", Docx).Should().Contain("لا يطابق امتداده"); // a DOCX renamed to .pptx
        _state.ValidateUpload("report.docx", Pdf).Should().Contain("لا يطابق امتداده");  // not a ZIP at all
    }

    [Theory]
    [InlineData("virus.exe")]
    [InlineData("page.html")]
    [InlineData("notes.txt")]
    [InlineData("noextension")]
    public void DisallowedExtension_IsRejected(string name)
    {
        _state.ValidateUpload(name, Pdf).Should().Contain("نوع غير مسموح");
    }

    [Fact]
    public void Messages_FollowTheUiLanguage()
    {
        _state.ToggleLanguage();

        _state.ValidateUpload("notes.pdf", Encoding.UTF8.GetBytes("text")).Should().Contain("does not match");
        _state.ValidateUpload("virus.exe", Pdf).Should().Contain("not allowed");
    }

    [Fact]
    public void ExtractionCrash_FailsTheUploadGracefully()
    {
        _extractor.Setup(x => x.Extract(It.IsAny<string>(), It.IsAny<byte[]>())).Throws(new NotSupportedException("bad zip"));
        string? toast = null;
        _state.OnNotify += n => toast = n.Message;

        _state.AddFile(5, "report.docx", "", 1, Docx).Should().BeFalse();

        toast.Should().Contain("تالفاً");
        _files.Verify(r => r.Add(It.IsAny<CourseFile>()), Times.Never);
    }
}
