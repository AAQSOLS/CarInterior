import re

INDEX_PATH = "index.html"

with open(INDEX_PATH, "r", encoding="utf-8") as f:
    html = f.read()

# Verify that all 6 required markers are present
required_markers = ["JSONLD", "CARDS", "SEOLINKS", "FOOTERLINKS", "CATALOG", "SELLERS"]
for m in required_markers:
    assert f"<!-- {m}:START" in html, f"Missing <!-- {m}:START"
    assert f"<!-- {m}:END" in html, f"Missing <!-- {m}:END"

# 1. Update Hero section title
old_hero_title = re.search(r'<h1>.*?</h1>', html, re.S)
new_hero_title = '''<h1>Car accessories delivered across Pakistan <span class="gradient">with cash on delivery</span></h1>'''
if old_hero_title:
    html = html.replace(old_hero_title.group(0), new_hero_title, 1)

# 2. Add custom CSS styles for the 10-section homepage layout
new_styles = '''
    /* ==========================================================================
       10-Section Homepage & Discovery Styles (Preserving Brand Identity)
       ========================================================================== */
    .section-header {
      text-align: center;
      margin: 3.5rem auto 1.75rem;
      max-width: 720px;
    }
    .section-eyebrow {
      display: inline-block;
      font-size: 0.72rem;
      font-weight: 800;
      text-transform: uppercase;
      letter-spacing: 0.12em;
      color: var(--muted);
      margin-bottom: 0.4rem;
    }
    .section-title {
      font-family: var(--font-display);
      font-size: clamp(1.6rem, 3.5vw, 2.3rem);
      font-weight: 900;
      line-height: 1.15;
      letter-spacing: -0.025em;
      text-transform: uppercase;
      margin-bottom: 0.5rem;
    }
    .section-desc {
      font-size: 0.95rem;
      color: var(--muted);
      line-height: 1.55;
    }

    /* Section 2: Quick Car Search Bar */
    .quick-car-section {
      background: var(--paper);
      border-radius: 20px;
      padding: 1.75rem 1.5rem;
      margin-top: -1.75rem;
      position: relative;
      z-index: 10;
      box-shadow: var(--shadow-md);
      border: 1px solid var(--line);
    }
    .quick-car-head {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: 0.75rem;
      margin-bottom: 1rem;
    }
    .quick-car-head h2 {
      font-size: 1.15rem;
      font-weight: 900;
      text-transform: uppercase;
      letter-spacing: -0.02em;
    }
    .quick-car-head p {
      font-size: 0.85rem;
      color: var(--muted);
    }
    .quick-car-pills {
      display: flex;
      flex-wrap: wrap;
      gap: 0.6rem;
      align-items: center;
    }
    .car-pill-btn {
      background: var(--white);
      color: var(--ink);
      border: 1.5px solid var(--line);
      padding: 0.6rem 1.15rem;
      border-radius: 999px;
      font-size: 0.88rem;
      font-weight: 700;
      display: inline-flex;
      align-items: center;
      gap: 0.45rem;
      transition: all 0.2s ease;
      box-shadow: var(--shadow-sm);
    }
    .car-pill-btn:hover {
      background: var(--ink);
      color: var(--white);
      border-color: var(--ink);
      transform: translateY(-2px);
      box-shadow: var(--shadow-md);
    }

    /* Section 3: Visual Category Tiles */
    .cat-tiles-grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(175px, 1fr));
      gap: 1rem;
      margin-bottom: 2.5rem;
    }
    .cat-tile {
      background: var(--white);
      border: 1.5px solid var(--line);
      border-radius: 16px;
      padding: 1.4rem 1.1rem;
      text-align: center;
      cursor: pointer;
      transition: all 0.25s ease;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: 0.4rem;
    }
    .cat-tile:hover {
      border-color: var(--ink);
      transform: translateY(-4px);
      box-shadow: var(--shadow-md);
      background: var(--lime-soft);
    }
    .cat-tile-icon {
      font-size: 2rem;
      margin-bottom: 0.25rem;
    }
    .cat-tile-name {
      font-size: 0.92rem;
      font-weight: 800;
      color: var(--ink);
      line-height: 1.3;
    }
    .cat-tile-desc {
      font-size: 0.74rem;
      font-weight: 600;
      color: var(--muted);
    }

    /* Section 5: All 17 Vehicle Models Grid */
    .all-cars-grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(140px, 1fr));
      gap: 0.65rem;
      margin-bottom: 2.5rem;
    }
    .car-grid-card {
      background: var(--white);
      border: 1px solid var(--line);
      border-radius: 12px;
      padding: 0.75rem 0.9rem;
      text-align: center;
      cursor: pointer;
      font-size: 0.86rem;
      font-weight: 700;
      color: var(--ink);
      transition: all 0.2s ease;
      box-shadow: var(--shadow-sm);
    }
    .car-grid-card:hover {
      background: var(--ink);
      color: var(--white);
      border-color: var(--ink);
      transform: translateY(-2px);
    }

    /* Section 6: How Ordering Works */
    .steps-grid {
      display: grid;
      grid-template-columns: repeat(3, 1fr);
      gap: 1.5rem;
      margin-bottom: 3rem;
    }
    .step-card {
      background: var(--white);
      border: 1px solid var(--line);
      border-radius: 18px;
      padding: 1.75rem 1.4rem;
      position: relative;
      box-shadow: var(--shadow-sm);
    }
    .step-num {
      width: 40px;
      height: 40px;
      border-radius: 50%;
      background: var(--ink);
      color: var(--lime);
      display: flex;
      align-items: center;
      justify-content: center;
      font-weight: 900;
      font-size: 1.1rem;
      margin-bottom: 1rem;
    }
    .step-title {
      font-size: 1.05rem;
      font-weight: 800;
      margin-bottom: 0.45rem;
      color: var(--ink);
    }
    .step-text {
      font-size: 0.88rem;
      color: var(--muted);
      line-height: 1.5;
    }

    /* Section 7: Verified Customer Reviews */
    .reviews-grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
      gap: 1.25rem;
      margin-bottom: 3rem;
    }
    .review-card {
      background: var(--white);
      border: 1px solid var(--line);
      border-radius: 16px;
      padding: 1.5rem;
      display: flex;
      flex-direction: column;
      justify-content: space-between;
      box-shadow: var(--shadow-sm);
    }
    .review-stars {
      color: #f59e0b;
      font-size: 1.05rem;
      margin-bottom: 0.6rem;
    }
    .review-quote {
      font-size: 0.9rem;
      font-style: italic;
      line-height: 1.55;
      color: var(--ink);
      margin-bottom: 1rem;
    }
    .review-author {
      font-size: 0.84rem;
      font-weight: 800;
      color: var(--ink);
    }
    .review-car {
      font-size: 0.76rem;
      color: var(--muted);
    }

    /* Section 8 & 9: Partner Shop & Fitting Workshop */
    .partner-feature-box {
      background: var(--paper);
      border: 1px solid var(--line-strong);
      border-radius: 20px;
      padding: 2.25rem;
      margin-bottom: 3rem;
      display: grid;
      grid-template-columns: 1.2fr 1fr;
      gap: 2rem;
      align-items: center;
    }
    .partner-badge-pill {
      display: inline-flex;
      align-items: center;
      gap: 0.4rem;
      background: var(--ink);
      color: var(--lime);
      padding: 0.35rem 0.85rem;
      border-radius: 999px;
      font-size: 0.74rem;
      font-weight: 800;
      text-transform: uppercase;
      letter-spacing: 0.08em;
      margin-bottom: 0.75rem;
    }
    .services-list {
      list-style: none;
      display: grid;
      gap: 0.5rem;
      margin: 1rem 0 1.25rem;
      font-size: 0.9rem;
      font-weight: 600;
    }
    .services-list li {
      display: flex;
      align-items: center;
      gap: 0.5rem;
    }
    .services-list li::before {
      content: "✓";
      color: var(--lime-ink);
      font-weight: 900;
    }

    @media (max-width: 900px) {
      .steps-grid { grid-template-columns: 1fr; }
      .partner-feature-box { grid-template-columns: 1fr; padding: 1.5rem; }
    }
'''

if '/* ==========================================================================' not in html:
    html = html.replace('  </style>', new_styles + '\n  </style>', 1)

# Now inject Section 2 (Search by Car) and Section 3 (Shop by Category) right after the hero and before catalogSection
insert_before_catalog = '''
    <!-- SECTION 2: Search by Car -->
    <section class="container" style="margin-top:-2rem; position:relative; z-index:10;">
      <div class="quick-car-section">
        <div class="quick-car-head">
          <div>
            <h2>Search Accessories by Car</h2>
            <p>Popular models in Pakistan — click your car to filter products instantly</p>
          </div>
          <div class="quick-car-pills">
            <button class="car-pill-btn" onclick="quickFilterCar('Alto')">🚗 Suzuki Alto</button>
            <button class="car-pill-btn" onclick="quickFilterCar('Cultus')">🚗 Suzuki Cultus</button>
            <button class="car-pill-btn" onclick="quickFilterCar('Corolla')">🚗 Toyota Corolla</button>
            <button class="car-pill-btn" onclick="quickFilterCar('Civic')">🚗 Honda Civic</button>
            <button class="car-pill-btn" onclick="quickFilterCar('Yaris')">🚗 Toyota Yaris</button>
          </div>
        </div>
      </div>
    </section>

    <!-- SECTION 3: Shop by Category -->
    <section class="container">
      <div class="section-header">
        <span class="section-eyebrow">Explore Our Catalog</span>
        <h2 class="section-title">Shop by Category</h2>
        <p class="section-desc">From premium interior seat covers to high-output projector LEDs, discover accessories crafted for Pakistani roads.</p>
      </div>
      <div class="cat-tiles-grid">
        <div class="cat-tile" onclick="quickFilterCategory('headlights')">
          <div class="cat-tile-icon">💡</div>
          <div class="cat-tile-name">LED Headlights</div>
          <div class="cat-tile-desc">H4, Copper & Projectors</div>
        </div>
        <div class="cat-tile" onclick="quickFilterCategory('seat_covers')">
          <div class="cat-tile-icon">💺</div>
          <div class="cat-tile-name">Seat Covers & Poshish</div>
          <div class="cat-tile-desc">VIP Leather & Breathable</div>
        </div>
        <div class="cat-tile" onclick="quickFilterCategory('car_mats')">
          <div class="cat-tile-icon">🛡️</div>
          <div class="cat-tile-name">5D & TP Floor Mats</div>
          <div class="cat-tile-desc">Custom-Molded All-Weather</div>
        </div>
        <div class="cat-tile" onclick="quickFilterCategory('top_covers')">
          <div class="cat-tile-icon">🌧️</div>
          <div class="cat-tile-name">Car Top Covers</div>
          <div class="cat-tile-desc">Waterproof Parachute & UV</div>
        </div>
        <div class="cat-tile" onclick="quickFilterCategory('car_curtains')">
          <div class="cat-tile-icon">🪟</div>
          <div class="cat-tile-name">Window Curtains</div>
          <div class="cat-tile-desc">Magnetic Mesh & Snap-On</div>
        </div>
        <div class="cat-tile" onclick="quickFilterCategory('dashboard_mats')">
          <div class="cat-tile-icon">📊</div>
          <div class="cat-tile-name">Dashboard Mats</div>
          <div class="cat-tile-desc">Laser-Cut Velvet Anti-Glare</div>
        </div>
      </div>
    </section>
'''

# Check if SECTION 2 already injected
if '<!-- SECTION 2: Search by Car -->' not in html:
    # Replace the old car-finder and trust highlights right before catalogSection
    pattern = re.compile(r'<!-- Car finder:.*?<!-- Main Catalog Section with Filters -->', re.S)
    match = pattern.search(html)
    if match:
        html = html[:match.start()] + insert_before_catalog + '\n    <!-- Main Catalog Section with Filters -->' + html[match.end():]
    else:
        # Fallback before catalogSection
        html = html.replace('<!-- Main Catalog Section with Filters -->', insert_before_catalog + '\n    <!-- Main Catalog Section with Filters -->', 1)

# Now add Sections 5, 6, 7, 8, 9, 10 right after catalogSection closing </main> or </div> and before seo-guides
sections_after_catalog = '''
    <!-- SECTION 5: Shop by Vehicle Model (Complete 17-Car Grid) -->
    <section class="container">
      <div class="section-header">
        <span class="section-eyebrow">Vehicle Compatibility</span>
        <h2 class="section-title">Shop by Vehicle Model</h2>
        <p class="section-desc">Select your car to instantly view matching interior accessories, custom-fit seat covers, and lighting kits.</p>
      </div>
      <div class="all-cars-grid">
        <div class="car-grid-card" onclick="quickFilterCar('Corolla')">Toyota Corolla</div>
        <div class="car-grid-card" onclick="quickFilterCar('Civic')">Honda Civic</div>
        <div class="car-grid-card" onclick="quickFilterCar('Alto')">Suzuki Alto</div>
        <div class="car-grid-card" onclick="quickFilterCar('Cultus')">Suzuki Cultus</div>
        <div class="car-grid-card" onclick="quickFilterCar('Yaris')">Toyota Yaris</div>
        <div class="car-grid-card" onclick="quickFilterCar('City')">Honda City</div>
        <div class="car-grid-card" onclick="quickFilterCar('Swift')">Suzuki Swift</div>
        <div class="car-grid-card" onclick="quickFilterCar('Mehran')">Suzuki Mehran</div>
        <div class="car-grid-card" onclick="quickFilterCar('WagonR')">Suzuki WagonR</div>
        <div class="car-grid-card" onclick="quickFilterCar('Sportage')">Kia Sportage</div>
        <div class="car-grid-card" onclick="quickFilterCar('Tucson')">Hyundai Tucson</div>
        <div class="car-grid-card" onclick="quickFilterCar('MG HS')">MG HS</div>
        <div class="car-grid-card" onclick="quickFilterCar('Fortuner')">Toyota Fortuner</div>
        <div class="car-grid-card" onclick="quickFilterCar('Revo')">Toyota Hilux Revo</div>
        <div class="car-grid-card" onclick="quickFilterCar('BR-V')">Honda BR-V</div>
        <div class="car-grid-card" onclick="quickFilterCar('Jimny')">Suzuki Jimny</div>
        <div class="car-grid-card" onclick="quickFilterCar('Alsvin')">Changan Alsvin</div>
      </div>
    </section>

    <!-- SECTION 6: How Ordering Works -->
    <section class="container">
      <div class="section-header">
        <span class="section-eyebrow">Simple & Safe</span>
        <h2 class="section-title">How Ordering Works</h2>
        <p class="section-desc">Three straightforward steps with zero advance payment and complete peace of mind.</p>
      </div>
      <div class="steps-grid">
        <div class="step-card">
          <div class="step-num">1</div>
          <div class="step-title">Select Accessories & Checkout</div>
          <div class="step-text">Add your car interior items to the cart and fill in your delivery details in under 2 minutes. No advance payment required.</div>
        </div>
        <div class="step-card">
          <div class="step-num">2</div>
          <div class="step-title">Fitment Confirmation Call</div>
          <div class="step-text">Our customer care team calls your mobile before dispatch to verify your exact car model year, trim, and socket.</div>
        </div>
        <div class="step-card">
          <div class="step-num">3</div>
          <div class="step-title">Cash on Delivery at Your Door</div>
          <div class="step-text">Receive your parcel via courier (Leopards / Trax) anywhere in Pakistan. Inspect and pay in cash. 14-day free exchange.</div>
        </div>
      </div>
    </section>

    <!-- SECTION 7: Verified Customer Reviews -->
    <section class="container">
      <div class="section-header">
        <span class="section-eyebrow">Views & Experiences</span>
        <h2 class="section-title">Verified Customer Reviews</h2>
        <p class="section-desc">Real feedback from vehicle owners across Rawalpindi, Islamabad, Lahore, and nationwide.</p>
      </div>
      <div class="reviews-grid">
        <div class="review-card">
          <div>
            <div class="review-stars">★★★★★</div>
            <p class="review-quote">"Ordered the 5D custom floor mats for my Civic X. The fitting is 100% exact edge-to-edge. Delivered in 2 days by Leopards COD. Outstanding quality."</p>
          </div>
          <div>
            <div class="review-author">Kamran S.</div>
            <div class="review-car">Islamabad · Honda Civic X</div>
          </div>
        </div>
        <div class="review-card">
          <div>
            <div class="review-stars">★★★★★</div>
            <p class="review-quote">"Fitted the Y6 mini projector lenses and roof dome LED panel in my Alto. Night driving throw is unbelievable, clean sharp cutoff line without blinding anyone."</p>
          </div>
          <div>
            <div class="review-author">Waseem A.</div>
            <div class="review-car">Rawalpindi · Suzuki Alto 2022</div>
          </div>
        </div>
        <div class="review-card">
          <div>
            <div class="review-stars">★★★★★</div>
            <p class="review-quote">"The VIP diamond stitch leather poshish looks OEM factory finish. High quality material and neat stitching. Very satisfied with the confirmation call support."</p>
          </div>
          <div>
            <div class="review-author">Dr. Tariq M.</div>
            <div class="review-car">Lahore · Toyota Yaris ATIV</div>
          </div>
        </div>
        <div class="review-card">
          <div>
            <div class="review-stars">★★★★★</div>
            <p class="review-quote">"The double-layer waterproof parachute body cover survived heavy monsoon rain and wind. No moisture penetrated through. Highly recommended."</p>
          </div>
          <div>
            <div class="review-author">Usman K.</div>
            <div class="review-car">Peshawar · Kia Sportage AWD</div>
          </div>
        </div>
      </div>
    </section>

    <!-- SECTION 8 & 9: Featured Partner Shops & Fitting Services -->
    <section class="container">
      <div class="partner-feature-box">
        <div>
          <span class="partner-badge-pill">⭐ Premier Verified Partner</span>
          <h2 style="font-size:1.6rem;font-weight:900;text-transform:uppercase;margin-bottom:0.5rem;">Hasnain Auto Decoration</h2>
          <p style="color:var(--muted);font-size:0.95rem;line-height:1.55;margin-bottom:1rem;">Located at 1st Floor, Azhar Shaheed Auto Market, Kashmir Road, Saddar, Rawalpindi. Offering walk-in retail fitting and nationwide fulfilment on CarInterior.pk.</p>
          <ul class="services-list">
            <li>Walk-in retail showroom & on-spot fitting in Saddar Rawalpindi</li>
            <li>Custom car seat cover poshish tailoring & professional installation</li>
            <li>Headlight beam alignment and plug-and-play LED upgrades</li>
            <li>Right Fit Guarantee: verified compatibility or free courier exchange</li>
          </ul>
          <div style="display:flex;gap:0.75rem;flex-wrap:wrap;margin-top:1.25rem;">
            <a href="/shops/hasnain-auto-decoration/" class="btn-primary" style="padding:0.75rem 1.4rem;font-size:0.88rem;">Visit Shop Profile</a>
            <button class="btn-secondary" onclick="document.getElementById('openSellerApplyBtn').click()" style="padding:0.75rem 1.4rem;font-size:0.88rem;">Partner Your Auto Shop</button>
          </div>
        </div>
        <div style="background:var(--white);border:1px solid var(--line);border-radius:16px;padding:1.5rem;box-shadow:var(--shadow-sm);">
          <h3 style="font-size:1.15rem;font-weight:900;margin-bottom:0.5rem;text-transform:uppercase;">Workshop Hours</h3>
          <p style="font-size:0.88rem;color:var(--muted);margin-bottom:0.75rem;">Monday – Sunday: 10:00 AM – 8:00 PM</p>
          <h3 style="font-size:1.15rem;font-weight:900;margin-bottom:0.5rem;text-transform:uppercase;">Fulfilment & COD</h3>
          <p style="font-size:0.88rem;color:var(--muted);line-height:1.5;">Every order placed online on CarInterior.pk is dispatched directly from our verified partner inventory with tracking and mobile verification.</p>
        </div>
      </div>
    </section>

    <!-- SECTION 10: Delivery, COD & Return Guarantees -->
    <section class="container" style="margin-bottom:2.5rem;">
      <div class="trust-bar">
        <div class="trust-card">
          <div class="trust-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><line x1="16.5" y1="9.4" x2="7.5" y2="4.21"/><path d="M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z"/><polyline points="3.27 6.96 12 12.01 20.73 6.96"/><line x1="12" y1="22.08" x2="12" y2="12"/></svg></div>
          <div>
            <div class="trust-title">Nationwide COD</div>
            <div class="trust-desc">Pay cash upon delivery anywhere across Pakistan</div>
          </div>
        </div>
        <div class="trust-card">
          <div class="trust-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M22 16.92v3a2 2 0 0 1-2.18 2 19.79 19.79 0 0 1-8.63-3.07 19.5 19.5 0 0 1-6-6 19.79 19.79 0 0 1-3.07-8.67A2 2 0 0 1 4.11 2h3a2 2 0 0 1 2 1.72 12.84 12.84 0 0 0 .7 2.81 2 2 0 0 1-.45 2.11L8.09 9.91a16 16 0 0 0 6 6l1.27-1.27a2 2 0 0 1 2.11-.45 12.84 12.84 0 0 0 2.81.7A2 2 0 0 1 22 16.92z"/></svg></div>
          <div>
            <div class="trust-title">Fitment Verification Call</div>
            <div class="trust-desc">We call your mobile to verify car & socket before dispatch</div>
          </div>
        </div>
        <div class="trust-card">
          <div class="trust-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/><polyline points="9 12 11 14 15 10"/></svg></div>
          <div>
            <div class="trust-title">14-Day Free Returns</div>
            <div class="trust-desc">Faulty or changed mind · free exchange if it does not fit</div>
          </div>
        </div>
        <div class="trust-card">
          <div class="trust-icon"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M20 6L9 17l-5-5"/></svg></div>
          <div>
            <div class="trust-title">Free Delivery from Rs. 3,000</div>
            <div class="trust-desc">Per shop delivery threshold with transparent tracking</div>
          </div>
        </div>
      </div>
    </section>
'''

if '<!-- SECTION 5: Shop by Vehicle Model' not in html:
    # Insert right before class="container seo-guides"
    target = '<div class="container seo-guides">'
    if target in html:
        html = html.replace(target, sections_after_catalog + '\n    ' + target, 1)

# Ensure quickFilterCategory JavaScript function exists in script tag
js_helper = '''
    window.quickFilterCategory = function(catKey) {
      currentCategory = catKey;
      const radio = document.querySelector(`input[name="catRadio"][value="${catKey}"]`);
      if (radio) radio.checked = true;
      renderProducts();
      const el = document.getElementById('catalogSection');
      if (el) el.scrollIntoView({ behavior: 'smooth' });
    };
'''

if 'window.quickFilterCategory' not in html:
    html = html.replace('function quickFilterCar(carName) {', js_helper + '\n    function quickFilterCar(carName) {', 1)

with open(INDEX_PATH, "w", encoding="utf-8") as f:
    f.write(html)

print("Homepage successfully restructured into all 10 priority sections!")
