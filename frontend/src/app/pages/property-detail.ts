import { Component, inject, OnInit, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { PropertyService } from '../core/property.service';
import { LeadService } from '../core/lead.service';
import { PropertyCard } from '../shared/property-card';
import { DocumentChecklist } from '../shared/document-checklist';
import { PropertyDto, NearbyFacilityDto, Review, RiskReport, formatPkr } from '../core/models';
import { TrustService } from '../core/trust.service';
import { AuthService } from '../core/auth.service';
import { ReviewService } from '../core/review.service';
import { ModerationService } from '../core/moderation.service';
import { assetUrl } from '../core/api';
import { SeoService } from '../core/seo.service';
import { DisplayService } from '../core/display.service';
import { ShortlistService } from '../core/shortlist.service';

@Component({
  selector: 'app-property-detail',
  imports: [CommonModule, FormsModule, RouterLink, PropertyCard, DocumentChecklist],
  templateUrl: './property-detail.html',
  styleUrl: './property-detail.scss'
})
export class PropertyDetail implements OnInit {
  private route = inject(ActivatedRoute);
  private properties = inject(PropertyService);
  private leads = inject(LeadService);
  private trust = inject(TrustService);
  private reviews = inject(ReviewService);
  private moderation = inject(ModerationService);
  private sanitizer = inject(DomSanitizer);
  private seo = inject(SeoService);
  display = inject(DisplayService);
  shortlist = inject(ShortlistService);
  auth = inject(AuthService);

  format = formatPkr;

  property = signal<PropertyDto | null>(null);
  similar = signal<PropertyDto[]>([]);
  loading = signal(true);
  error = signal('');
  activeImage = signal(0);
  activeVideo = signal(0);
  activeFloorPlan = signal(0);
  risk = signal<RiskReport | null>(null);
  approvedReviews = signal<Review[]>([]);

  rating = 5;
  reviewComment = '';
  reviewSending = signal(false);
  reviewDone = signal(false);
  reviewError = signal('');
  reportReason = '';
  reportSending = signal(false);
  reportDone = signal(false);
  reportError = signal('');

  nearby = signal<NearbyFacilityDto[]>([]);

  name = '';
  email = '';
  phone = '';
  message = 'I am interested in this property. Please contact me.';
  /** Honeypot, bound to a hidden input. A real visitor never fills it. */
  website = '';
  sending = signal(false);
  sent = signal(false);
  formError = signal('');

  ngOnInit(): void {
    const id = Number(this.route.snapshot.paramMap.get('id'));

    this.properties.get(id).subscribe({
      next: p => {
        const listing = { ...p, imageUrls: p.imageUrls.map(assetUrl), videoUrls: p.videoUrls.map(assetUrl), floorPlanUrls: p.floorPlanUrls.map(assetUrl) };
        this.property.set(listing);
        this.shortlist.viewed(id);
        this.seo.setProperty(listing);
        this.loading.set(false);
        this.message = `I am interested in "${p.title}" (${formatPkr(p.price, p.listingType)}). Please contact me.`;
      },
      error: () => {
        this.error.set('Property not found.');
        this.loading.set(false);
      }
    });

    this.trust.report(id).subscribe({
      next: report => this.risk.set(report),
      error: () => this.risk.set(null)
    });

    this.reviews.list(id).subscribe({
      next: items => this.approvedReviews.set(items),
      error: () => this.approvedReviews.set([])
    });

    this.properties.nearby(id).subscribe({
      next: items => this.nearby.set(items),
      error: () => this.nearby.set([])
    });

    this.properties.search({ pageSize: 12 }).subscribe(res => {
      this.similar.set(res.items
        .filter(p => p.id !== id)
        .slice(0, 3)
        .map(p => ({ ...p, imageUrls: p.imageUrls.map(assetUrl) })));
    });
  }

  imageUrl(path: string): string {
    return assetUrl(path);
  }

  videoUrl(path: string): string {
    return assetUrl(path);
  }

  /** Groups nearby facilities by category for display. */
  facilityGroups(): { category: string; items: { name: string; address: string; distanceKm: number }[] }[] {
    const groups: { category: string; items: { name: string; address: string; distanceKm: number }[] }[] = [];
    for (const f of this.nearby()) {
      let g = groups.find(x => x.category === f.category);
      if (!g) {
        g = { category: f.category, items: [] };
        groups.push(g);
      }
      g.items.push({ name: f.name, address: f.address, distanceKm: f.distanceKm });
    }
    return groups;
  }

  videoThumb(i: number): string {
    const p = this.property();
    const urls = p?.imageUrls ?? [];
    const n = urls.length || 1;
    return this.imageUrl(urls[Math.min(i, n - 1)] ?? '');
  }

  floorPlanUrl(path: string): string {
    return assetUrl(path);
  }

  addedLabel(): string {
    const p = this.property();
    if (!p) return '';
    const days = Math.floor((Date.now() - new Date(p.createdAt).getTime()) / 86400000);
    if (days < 30) return `Added ${days}d ago`;
    return `Added ${Math.floor(days / 30)}mo ago`;
  }

  shareUrl(): string {
    return window.location.origin + '/property/' + this.property()?.id;
  }

  shareWhatsApp(): void {
    window.open(`https://wa.me/?text=${encodeURIComponent('Check this property: ' + (this.property()?.title ?? ''))}`, '_blank');
  }

  shareFacebook(): void {
    window.open(`https://www.facebook.com/sharer/sharer.php?u=${encodeURIComponent(this.shareUrl())}`, '_blank');
  }

  shareNative(): void {
    if (navigator.share) {
      navigator.share({ title: this.property()?.title, url: this.shareUrl() });
    }
  }

  mapUrl(): SafeResourceUrl {
    const p = this.property();
    if (!p) return this.sanitizer.bypassSecurityTrustResourceUrl('about:blank');
    const d = 0.02;
    const bbox = `${p.longitude - d},${p.latitude - d},${p.longitude + d},${p.latitude + d}`;
    const url = `https://www.openstreetmap.org/export/embed.html?bbox=${encodeURIComponent(bbox)}&layer=mapnik&marker=${p.latitude},${p.longitude}`;
    return this.sanitizer.bypassSecurityTrustResourceUrl(url);
  }

  submitReview(): void {
    const p = this.property();
    if (!p || !this.reviewComment.trim()) {
      this.reviewError.set('Comment is required.');
      return;
    }
    this.reviewSending.set(true);
    this.reviewError.set('');
    this.reviews.create({
      propertyListingId: p.id, rating: this.rating, comment: this.reviewComment.trim()
    }).subscribe({
      next: () => {
        this.reviewDone.set(true);
        this.reviewComment = '';
        this.reviewSending.set(false);
      },
      error: () => {
        this.reviewError.set('Review was not submitted. Please try again.');
        this.reviewSending.set(false);
      }
    });
  }

  submitReport(): void {
    const p = this.property();
    if (!p || !this.reportReason.trim()) {
      this.reportError.set('Reason is required.');
      return;
    }
    this.reportSending.set(true);
    this.reportError.set('');
    this.moderation.report({
      propertyListingId: p.id, reason: this.reportReason.trim()
    }).subscribe({
      next: () => {
        this.reportDone.set(true);
        this.reportReason = '';
        this.reportSending.set(false);
      },
      error: () => {
        this.reportError.set('Report was not submitted. Please try again.');
        this.reportSending.set(false);
      }
    });
  }

  sendInquiry(): void {
    const p = this.property();
    if (!p || !this.name || !this.email || !this.phone) {
      this.formError.set('Name, email and phone number are required.');
      return;
    }

    this.sending.set(true);
    this.formError.set('');
    this.leads.create({
      name: this.name,
      email: this.email,
      phone: this.phone,
      message: this.message,
      propertyListingId: p.id,
      website: this.website
    }).subscribe({
      next: () => {
        this.sent.set(true);
        this.sending.set(false);
      },
      error: () => {
        this.formError.set('Inquiry was not sent. Please try again.');
        this.sending.set(false);
      }
    });
  }
}
