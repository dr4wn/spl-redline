using SplRedline.Web;

namespace SplRedline.Tests;

public class FormatTests
{
    [Theory]
    [InlineData("LISINOPRIL TABLET [ACTAVIS PHARMA, INC.]", "Lisinopril tablet")]
    [InlineData("KEYTRUDA (PEMBROLIZUMAB) INJECTION, POWDER, LYOPHILIZED, FOR SOLUTION KEYTRUDA (PEMBROLIZUMAB) INJECTION, SOLUTION [MERCK SHARP & DOHME LLC ]",
        "Keytruda (pembrolizumab) injection, powder, lyophilized, for solution; Keytruda (pembrolizumab) injection, solution")]
    [InlineData("XARELTO (RIVAROXABAN) TABLET, FILM COATED XARELTO (RIVAROXABAN) TABLET, FILM COATED XARELTO (RIVAROXABAN) KIT [JANSSEN PHARMACEUTICALS, INC.]",
        "Xarelto (rivaroxaban) tablet, film coated; Xarelto (rivaroxaban) kit")]
    [InlineData("ELIQUIS (APIXABAN) TABLET, FILM COATED ELIQUIS 30-DAY STARTER PACK (APIXABAN) KIT [E.R. SQUIBB & SONS, L.L.C.]",
        "Eliquis (apixaban) tablet, film coated; Eliquis 30-day starter pack (apixaban) kit")]
    [InlineData("METFORMIN HYDROCHLORIDE TABLET, EXTENDED RELEASE (METFORMIN HCL ER) [X]", "Metformin hydrochloride tablet, extended release (metformin HCL ER)")]
    [InlineData("INSULIN (INSULIN HUMAN) INJECTION", "Insulin (insulin human) injection")]
    public void Product_name_drops_labeler_splits_products_and_uses_sentence_case(string title, string expected) =>
        Assert.Equal(expected, Format.ProductName(title));
}
